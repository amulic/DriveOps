using DriveOps.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Stripe;

namespace DriveOps.Infrastructure.Payments
{
    /// <summary>
    /// Stripe implementation of <see cref="IPaymentGateway"/>.
    /// Card data never touches our servers — the mobile app talks to Stripe via PaymentSheet;
    /// this service only creates intents/keys and charges saved cards.
    /// </summary>
    public class StripePaymentGateway : IPaymentGateway
    {
        private readonly string _secretKey;
        private readonly string _fallbackSecretKey;
        private readonly ILogger<StripePaymentGateway> _logger;

        // Created lazily so resolving IPaymentGateway never fails at startup.
        // Trip estimation (and every non-payment flow) can therefore run even
        // when Stripe is not configured.
        private StripeClient? _client;
        private StripeClient? _fallbackClient;

        public StripePaymentGateway(
            string secretKey,
            string? fallbackSecretKey,
            ILogger<StripePaymentGateway> logger)
        {
            _secretKey = secretKey ?? "";
            _fallbackSecretKey = fallbackSecretKey ?? "";
            _logger = logger;
        }

        private StripeClient Client => _client ??= BuildClient(_secretKey, "Stripe:SecretKey");

        private StripeClient FallbackClient =>
            _fallbackClient ??= BuildClient(_fallbackSecretKey, "Stripe:FallbackSecretKey");

        private bool HasFallback =>
            !string.IsNullOrWhiteSpace(_fallbackSecretKey) && _fallbackSecretKey != _secretKey;

        private static StripeClient BuildClient(string secretKey, string settingName)
        {
            if (string.IsNullOrWhiteSpace(secretKey))
                throw new PaymentGatewayException(
                    $"Stripe is not configured. Set '{settingName}'.");
            return new StripeClient(secretKey);
        }

        public Task<string> CreateCustomerAsync(string name, string? email, string? phone, Guid keycloakId) =>
            ExecuteAsync("create Stripe customer", async client =>
            {
                var customer = await new CustomerService(client).CreateAsync(new CustomerCreateOptions
                {
                    Name = name,
                    Email = email,
                    Phone = phone,
                    Metadata = new Dictionary<string, string> { ["keycloakId"] = keycloakId.ToString() }
                });
                return customer.Id;
            });

        public Task<GatewaySetupSession> CreateSetupSessionAsync(string gatewayCustomerId) =>
            ExecuteAsync("create setup session", async client =>
            {
                var setupIntent = await new SetupIntentService(client).CreateAsync(new SetupIntentCreateOptions
                {
                    Customer = gatewayCustomerId,
                    AutomaticPaymentMethods = new SetupIntentAutomaticPaymentMethodsOptions { Enabled = true }
                });

                var ephemeralKey = await CreateEphemeralKeyAsync(client, gatewayCustomerId);

                return new GatewaySetupSession(setupIntent.ClientSecret, ephemeralKey, gatewayCustomerId);
            });

        public Task<IReadOnlyList<GatewaySavedCard>> ListCardsAsync(string gatewayCustomerId) =>
            ExecuteAsync("list saved cards", async client =>
            {
                var methods = await new PaymentMethodService(client).ListAsync(new PaymentMethodListOptions
                {
                    Customer = gatewayCustomerId,
                    Type = "card"
                });

                return (IReadOnlyList<GatewaySavedCard>)methods.Data
                    .Where(m => m.Card != null)
                    .Select(m => new GatewaySavedCard(
                        m.Id,
                        m.Card.Brand ?? "card",
                        m.Card.Last4 ?? "****",
                        (int)m.Card.ExpMonth,
                        (int)m.Card.ExpYear))
                    .ToList();
            });

        public Task DetachCardAsync(string gatewayCustomerId, string paymentMethodId) =>
            ExecuteAsync("delete saved card", async client =>
            {
                var service = new PaymentMethodService(client);
                var method = await service.GetAsync(paymentMethodId);
                if (method.CustomerId != gatewayCustomerId)
                    throw new PaymentGatewayException("Payment method does not belong to this customer.");

                await service.DetachAsync(paymentMethodId);
                return true;
            });

        public Task<string> ChargeOffSessionAsync(
            string gatewayCustomerId, decimal amount, string currency,
            string idempotencyKey, IDictionary<string, string> metadata) =>
            ExecuteAsync("charge saved card", async client =>
            {
                // Off-session charges need an explicit payment method — use the customer's most recent card.
                var methods = await new PaymentMethodService(client).ListAsync(new PaymentMethodListOptions
                {
                    Customer = gatewayCustomerId,
                    Type = "card"
                });
                var defaultCard = methods.Data
                    .Where(m => m.Card != null)
                    .FirstOrDefault()
                    ?? throw new PaymentGatewayException("Customer has no saved card to charge.");

                var service = new PaymentIntentService(client);
                var intent = await service.CreateAsync(new PaymentIntentCreateOptions
                {
                    Amount = ToMinorUnits(amount),
                    Currency = currency,
                    Customer = gatewayCustomerId,
                    Metadata = new Dictionary<string, string>(metadata)
                }, new RequestOptions { IdempotencyKey = idempotencyKey });

                try
                {
                    // Separate create/confirm: a declined confirm still leaves us the PaymentIntent id,
                    // which the ledger row needs so the async webhook can find it.
                    await service.ConfirmAsync(intent.Id, new PaymentIntentConfirmOptions
                    {
                        PaymentMethod = defaultCard.Id,
                        OffSession = true
                    });
                    return intent.Id;
                }
                catch (StripeException ex) when (!IsPermissionDenied(ex))
                {
                    throw new PaymentGatewayException(
                        Describe(ex, "charge saved card"), ex) { PaymentIntentId = intent.Id };
                }
            });

        public Task<GatewayPaymentIntentSession> CreateOnSessionPaymentIntentAsync(
            string gatewayCustomerId, decimal amount, string currency,
            string idempotencyKey, IDictionary<string, string> metadata) =>
            ExecuteAsync("create retry payment", async client =>
            {
                var intent = await new PaymentIntentService(client).CreateAsync(new PaymentIntentCreateOptions
                {
                    Amount = ToMinorUnits(amount),
                    Currency = currency,
                    Customer = gatewayCustomerId,
                    // Save the card used for the retry as the new default for future off-session charges.
                    SetupFutureUsage = "off_session",
                    AutomaticPaymentMethods = new PaymentIntentAutomaticPaymentMethodsOptions { Enabled = true },
                    Metadata = new Dictionary<string, string>(metadata)
                }, new RequestOptions { IdempotencyKey = idempotencyKey });

                var ephemeralKey = await CreateEphemeralKeyAsync(client, gatewayCustomerId);

                return new GatewayPaymentIntentSession(intent.Id, intent.ClientSecret, ephemeralKey, gatewayCustomerId);
            });

        public Task<GatewayRefundResult> RefundAsync(
            string paymentIntentId, decimal? amount, string currency,
            string idempotencyKey, IDictionary<string, string> metadata) =>
            ExecuteAsync("refund payment", async client =>
            {
                var refund = await new RefundService(client).CreateAsync(new RefundCreateOptions
                {
                    PaymentIntent = paymentIntentId,
                    Amount = amount.HasValue ? ToMinorUnits(amount.Value) : null,
                    Reason = "requested_by_customer",
                    Metadata = new Dictionary<string, string>(metadata)
                }, new RequestOptions { IdempotencyKey = idempotencyKey });

                return new GatewayRefundResult(
                    refund.Id,
                    refund.Amount / 100m,
                    refund.Status ?? "succeeded");
            });

        public GatewayWebhookEvent ConstructWebhookEvent(string rawBody, string signatureHeader, string webhookSecret)
        {
            try
            {
                var stripeEvent = EventUtility.ConstructEvent(rawBody, signatureHeader, webhookSecret);

                if (stripeEvent.Data?.Object is not PaymentIntent intent)
                    return new GatewayWebhookEvent(stripeEvent.Type, "", null);

                Guid? tripId = null;
                if (intent.Metadata != null
                    && intent.Metadata.TryGetValue("tripId", out var rawTripId)
                    && Guid.TryParse(rawTripId, out var parsedTripId))
                {
                    tripId = parsedTripId;
                }

                return new GatewayWebhookEvent(
                    stripeEvent.Type,
                    intent.Id,
                    intent.LastPaymentError?.Message,
                    tripId);
            }
            catch (StripeException ex)
            {
                throw Wrap(ex, "verify webhook signature");
            }
        }

        /// <summary>
        /// Runs a Stripe operation with the primary key. If Stripe rejects the
        /// key for a missing permission (HTTP 403), retries once with the
        /// fallback key (same account). A rejected call was never executed, so
        /// the retry is safe; callers also pass idempotency keys for mutations.
        /// </summary>
        private async Task<T> ExecuteAsync<T>(string operation, Func<StripeClient, Task<T>> action)
        {
            try
            {
                return await action(Client);
            }
            catch (StripeException ex) when (IsPermissionDenied(ex) && HasFallback)
            {
                _logger.LogWarning(
                    "Primary Stripe key lacks permission for '{Operation}' ({Detail}); retrying with the fallback key.",
                    operation, ex.StripeError?.Message ?? ex.Message);
                try
                {
                    return await action(FallbackClient);
                }
                catch (StripeException fallbackEx)
                {
                    throw Wrap(fallbackEx, operation);
                }
            }
            catch (StripeException ex)
            {
                throw Wrap(ex, operation);
            }
        }

        private static bool IsPermissionDenied(StripeException ex) =>
            (int)ex.HttpStatusCode == 403;

        private async Task<string> CreateEphemeralKeyAsync(StripeClient client, string gatewayCustomerId)
        {
            var key = await new EphemeralKeyService(client).CreateAsync(new EphemeralKeyCreateOptions
            {
                Customer = gatewayCustomerId,
                // explicit Stripe-Version for the mobile SDK.
                StripeVersion = StripeConfiguration.ApiVersion
            });
            return key.Secret;
        }

        private static long ToMinorUnits(decimal amount) =>
            (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);

        private string Describe(StripeException ex, string operation)
        {
            var detail = ex.StripeError?.Message ?? ex.Message;
            return $"Stripe failed to {operation}: {detail}";
        }

        private PaymentGatewayException Wrap(StripeException ex, string operation)
        {
            var detail = ex.StripeError?.Message ?? ex.Message;
            _logger.LogWarning(ex, "Stripe {Operation} failed: {Detail}", operation, detail);
            return new PaymentGatewayException($"Stripe failed to {operation}: {detail}", ex);
        }
    }
}
