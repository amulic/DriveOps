using System.Text;
using System.Text.Json;
using DriveOps.RealTime.Contracts.DTOs;
using DriveOps.RealTime.Contracts.Enums;
using DriveOps.RealTime.Contracts.Events;
using DriveOps.RealTime.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace DriveOps.RealTime.Infrastructure.RabbitMQ;

public class TripEventConsumer : BackgroundService
{
    private readonly IConnection _connection;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TripEventConsumer> _logger;
    private IChannel? _channel;

    private const string Exchange = "driveops.trips";

    public TripEventConsumer(
        IConnection connection,
        IServiceScopeFactory scopeFactory,
        ILogger<TripEventConsumer> logger)
    {
        _connection = connection;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _channel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await _channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, cancellationToken: stoppingToken);
        await _channel.ExchangeDeclareAsync("driveops.dlx", ExchangeType.Topic, durable: true, cancellationToken: stoppingToken);

        var queues = new Dictionary<string, string>
        {
            { "realtime.trip.requested", "trip.requested" },
            { "realtime.trip.assigned", "trip.assigned" },
            { "realtime.trip.started", "trip.started" },
            { "realtime.trip.completed", "trip.completed" },
            { "realtime.trip.cancelled", "trip.cancelled" },
            { "realtime.trip.declined", "trip.declined" }
        };

        foreach (var (queue, routingKey) in queues)
        {
            await _channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
                arguments: new Dictionary<string, object?>
                {
                    { "x-dead-letter-exchange", "driveops.dlx" }
                },
                cancellationToken: stoppingToken);
            await _channel.QueueBindAsync(queue, Exchange, routingKey, cancellationToken: stoppingToken);
        }

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            try
            {
                var body = Encoding.UTF8.GetString(ea.Body.Span);

                using var scope = _scopeFactory.CreateScope();
                var notifications = scope.ServiceProvider.GetRequiredService<INotificationHubService>();
                var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
                var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();

                // Persisting a notification must never NACK an event whose
                // real-time pushes already succeeded, so failures are logged
                // and swallowed per recipient.
                async Task PersistAsync(string type, string title, string message, Guid tripId, params Guid?[] recipients)
                {
                    foreach (var recipient in recipients)
                    {
                        if (!recipient.HasValue) continue;
                        try
                        {
                            await notificationService.CreateAsync(recipient.Value, type, title, message, tripId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Failed to persist {Type} notification for user {UserId} (trip {TripId})",
                                type, recipient, tripId);
                        }
                    }
                }

                switch (ea.RoutingKey)
                {
                    case "trip.requested":
                        var requested = JsonSerializer.Deserialize<TripRequestedEvent>(body)!;
                        await notifications.SendNewTripRequestAsync(new TripRequestDto(
                            requested.TripId, requested.CustomerId, requested.TripType,
                            requested.PickupLatitude, requested.PickupLongitude, requested.PickupAddress,
                            requested.DropoffLatitude, requested.DropoffLongitude, requested.DropoffAddress,
                            requested.EstimatedFare, requested.RequestedAt));
                        break;

                    case "trip.assigned":
                        var assigned = JsonSerializer.Deserialize<TripAssignedEvent>(body)!;
                        if (assigned.CustomerKeycloakId.HasValue && assigned.DriverKeycloakId.HasValue)
                        {
                            await notifications.SendTripAssignedAsync(assigned.CustomerKeycloakId.Value, new TripAssignedDto(
                                assigned.TripId, assigned.DriverId, assigned.VehicleId,
                                assigned.DriverName, assigned.DriverLatitude, assigned.DriverLongitude, assigned.AssignedAt));
                            await chat.GetOrCreateTripConversationAsync(assigned.TripId, assigned.CustomerKeycloakId.Value, assigned.DriverKeycloakId.Value);
                        }
                        else
                        {
                            _logger.LogWarning("Trip {TripId} assigned event missing KeycloakIds, skipping notification", assigned.TripId);
                        }

                        // The driver is only in their personal user-{keycloakId} group — driver-{id}
                        // is only joined while online, so it is not a reliable assignment channel.
                        if (assigned.DriverKeycloakId.HasValue)
                        {
                            await notifications.SendTripStatusChangedToUserAsync(assigned.DriverKeycloakId.Value,
                                new TripStatusChangedDto(assigned.TripId, TripStatus.Assigned, assigned.CustomerId, assigned.DriverId, assigned.AssignedAt));
                        }

                        await PersistAsync("TripAssigned", "New trip assigned",
                            "You have been assigned a new trip.", assigned.TripId, assigned.DriverKeycloakId);
                        await PersistAsync("TripAssigned", "Driver assigned",
                            $"{assigned.DriverName} is on the way to pick you up.", assigned.TripId, assigned.CustomerKeycloakId);
                        break;

                    case "trip.started":
                        var started = JsonSerializer.Deserialize<TripStartedEvent>(body)!;
                        var startedDto = new TripStatusChangedDto(started.TripId, TripStatus.InProgress, started.CustomerId, started.DriverId, started.PickupTime);
                        if (started.DriverKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(started.DriverKeycloakId.Value, startedDto);
                        else
                            await notifications.SendTripStatusChangedAsync(started.DriverId, startedDto);
                        if (started.CustomerKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(started.CustomerKeycloakId.Value, startedDto);

                        await PersistAsync("TripStarted", "Trip started",
                            "Your trip has started.", started.TripId, started.CustomerKeycloakId);
                        break;

                    case "trip.completed":
                        var completed = JsonSerializer.Deserialize<TripCompletedEvent>(body)!;
                        var completedDto = new TripStatusChangedDto(completed.TripId, TripStatus.Completed, completed.CustomerId, completed.DriverId, completed.DropoffTime);
                        if (completed.DriverKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(completed.DriverKeycloakId.Value, completedDto);
                        else
                            await notifications.SendTripStatusChangedAsync(completed.DriverId, completedDto);
                        if (completed.CustomerKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(completed.CustomerKeycloakId.Value, completedDto);

                        await PersistAsync("TripCompleted", "Trip completed",
                            "Your trip is complete. Thanks for riding with DriveOps.", completed.TripId, completed.CustomerKeycloakId);
                        await PersistAsync("TripCompleted", "Trip completed",
                            "The trip has been marked complete.", completed.TripId, completed.DriverKeycloakId);

                        await chat.CloseConversationByTripIdAsync(completed.TripId);
                        break;

                    case "trip.cancelled":
                        var cancelled = JsonSerializer.Deserialize<TripCancelledEvent>(body)!;
                        var cancelledDto = new TripStatusChangedDto(cancelled.TripId, TripStatus.Cancelled, cancelled.CustomerId, cancelled.DriverId, cancelled.CancelledAt);
                        if (cancelled.CustomerKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(cancelled.CustomerKeycloakId.Value, cancelledDto);
                        if (cancelled.DriverKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(cancelled.DriverKeycloakId.Value, cancelledDto);
                        else if (cancelled.DriverId.HasValue)
                            await notifications.SendTripStatusChangedAsync(cancelled.DriverId.Value, cancelledDto);

                        var cancelCustomerMessage = string.IsNullOrWhiteSpace(cancelled.Reason)
                            ? "Your trip was cancelled."
                            : $"Your trip was cancelled: {cancelled.Reason}";
                        var cancelDriverMessage = string.IsNullOrWhiteSpace(cancelled.Reason)
                            ? "The trip was cancelled."
                            : $"The trip was cancelled: {cancelled.Reason}";
                        await PersistAsync("TripCancelled", "Trip cancelled",
                            cancelCustomerMessage, cancelled.TripId, cancelled.CustomerKeycloakId);
                        await PersistAsync("TripCancelled", "Trip cancelled",
                            cancelDriverMessage, cancelled.TripId, cancelled.DriverKeycloakId);

                        await chat.CloseConversationByTripIdAsync(cancelled.TripId);
                        break;

                    case "trip.declined":
                        var declined = JsonSerializer.Deserialize<TripDeclinedEvent>(body)!;
                        var declinedDto = new TripStatusChangedDto(declined.TripId, TripStatus.Declined, declined.CustomerId, declined.DriverId, declined.DeclinedAt);
                        if (declined.CustomerKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(declined.CustomerKeycloakId.Value, declinedDto);
                        if (declined.DriverKeycloakId.HasValue)
                            await notifications.SendTripStatusChangedToUserAsync(declined.DriverKeycloakId.Value, declinedDto);
                        else if (declined.DriverId.HasValue)
                            await notifications.SendTripStatusChangedAsync(declined.DriverId.Value, declinedDto);

                        await PersistAsync("TripDeclined", "Driver declined",
                            "The driver declined your trip request. Please try again.", declined.TripId, declined.CustomerKeycloakId);

                        // The declined trip is terminal for this assignment — close the
                        // trip conversation so it accepts no new messages. History is kept.
                        await chat.CloseConversationByTripIdAsync(declined.TripId);
                        break;
                }

                await _channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing trip event on route {RoutingKey}", ea.RoutingKey);
                await _channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            }
        };

        foreach (var (queue, _) in queues)
            await _channel.BasicConsumeAsync(queue, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (_channel != null)
            await _channel.DisposeAsync();
    }
}
