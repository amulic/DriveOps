using DriveOps.Application.DependencyInjection;
using DriveOps.Application.Helpers;
using DriveOps.API.Controllers;
using DriveOps.Infrastructure.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;

JwtSecurityTokenHandler.DefaultMapInboundClaims = false;

// Local dev: load secrets from DriveOpsAPI/.env into the environment before config is built.
DotEnvLoader.Load();

// API-specific alias so both services can share one .env (they use different databases).
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"))
    && Environment.GetEnvironmentVariable("DRIVEOPS_API_CONNECTION") is { Length: > 0 } apiConnection)
{
    Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", apiConnection);
}

// The same .env is consumed by compose (STRIPE_*) and `dotnet run`. Map the
// shared names onto the configuration keys so the API needs no user-secrets or
// launcher arguments for Stripe.
static void AliasEnv(string source, string destination)
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(destination))
        && Environment.GetEnvironmentVariable(source) is { Length: > 0 } value)
    {
        Environment.SetEnvironmentVariable(destination, value);
    }
}

AliasEnv("STRIPE_SECRET_KEY", "Stripe__SecretKey");
AliasEnv("STRIPE_FALLBACK_SECRET_KEY", "Stripe__FallbackSecretKey");
AliasEnv("STRIPE_WEBHOOK_SECRET", "Stripe__WebhookSecret");

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers(options =>
{
    // FluentValidation failures -> 400 with field-level messages.
    options.Filters.Add<ValidationExceptionFilter>();
});
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Enter JWT Authorization from Keycloak"
    });

    options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
        new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException(
        "Connection string 'DefaultConnection' is not configured. Provide DriveOpsAPI/.env " +
        "(DRIVEOPS_API_CONNECTION) or set ConnectionStrings__DefaultConnection.");

// DI - Infrastructure (DbContext, Repositories, External Services)
var osrmBaseUrl = builder.Configuration["Osrm:BaseUrl"];
var nominatimBaseUrl = builder.Configuration["Nominatim:BaseUrl"];
builder.Services.AddInfrastructure(connectionString, osrmBaseUrl, nominatimBaseUrl);

// DI - RabbitMQ (Event Publishing + Consumers)
var rabbitHost = builder.Configuration["RabbitMQ:HostName"] ?? "localhost";
var rabbitPort = int.Parse(builder.Configuration["RabbitMQ:Port"] ?? "5672");
var rabbitUser = builder.Configuration["RabbitMQ:UserName"] ?? "guest";
var rabbitPass = builder.Configuration["RabbitMQ:Password"] ?? "";
builder.Services.AddRabbitMq(rabbitHost, rabbitPort, rabbitUser, rabbitPass);

// DI - Application (Services)
builder.Services.AddApplication();

// DI - Payments (Stripe gateway + non-secret options; secrets come from .env/env/user-secrets)
builder.Services.AddPayments(
    builder.Configuration["Stripe:SecretKey"],
    builder.Configuration["Stripe:FallbackSecretKey"]);
builder.Services.AddSingleton(new DriveOps.Application.Services.PaymentServiceOptions
{
    Currency = builder.Configuration["Stripe:Currency"] ?? "eur",
    WebhookSecret = builder.Configuration["Stripe:WebhookSecret"] ?? ""
});

// Fare Calculator configuration
builder.Services.Configure<FareCalculatorOptions>(
    builder.Configuration.GetSection("FareCalculator"));
var fareSection = builder.Configuration.GetSection("FareCalculator");
var configuredFareOptions = new FareCalculatorOptions
{
    BaseFare = fareSection.GetValue<decimal>("BaseFare", 2.50m),
    PerKmRate = fareSection.GetValue<decimal>("PerKmRate", 1.50m),
    PerMinuteRate = fareSection.GetValue<decimal>("PerMinuteRate", 0.25m),
    PremiumMultiplier = fareSection.GetValue<decimal>("PremiumMultiplier", 1.5m),
    SharedMultiplier = fareSection.GetValue<decimal>("SharedMultiplier", 0.7m)
};
if (fareSection.Exists())
{
    FareCalculator.Configure(configuredFareOptions);
}
// Admin-managed fare settings fall back to these appsettings defaults.
builder.Services.AddSingleton(configuredFareOptions);

// Keycloak
var keycloakAuthority = builder.Configuration["Keycloak:Authority"];
// Extra issuers for container-to-container calls (Keycloak reachable as "keycloak:8080"
// inside compose while clients still receive "localhost:8081" tokens).
var extraValidIssuers = builder.Configuration.GetSection("Keycloak:ValidIssuers").Get<string[]>() ?? [];

// Tokens can be issued through any host the client used to reach Keycloak: localhost
// (desktop / adb reverse), the Android emulator loopback alias (10.0.2.2), or the
// container-network name. Derive the loopback variants from the configured authority
// so compose's internal authority does not hide the host-facing issuers.
var validIssuers = new List<string>();
void AddValidIssuer(string? issuer)
{
    if (!string.IsNullOrWhiteSpace(issuer) && !validIssuers.Contains(issuer))
        validIssuers.Add(issuer!);
}

AddValidIssuer(keycloakAuthority);
if (Uri.TryCreate(keycloakAuthority, UriKind.Absolute, out var keycloakAuthorityUri))
{
    var realmPath = keycloakAuthorityUri.AbsolutePath.TrimEnd('/');
    AddValidIssuer($"{keycloakAuthorityUri.Scheme}://localhost:{keycloakAuthorityUri.Port}{realmPath}");
    AddValidIssuer($"{keycloakAuthorityUri.Scheme}://127.0.0.1:{keycloakAuthorityUri.Port}{realmPath}");
    AddValidIssuer($"{keycloakAuthorityUri.Scheme}://10.0.2.2:{keycloakAuthorityUri.Port}{realmPath}");
}
foreach (var issuer in extraValidIssuers)
    AddValidIssuer(issuer);

builder.Services.AddAuthentication("Bearer")
   .AddJwtBearer("Bearer", options =>
   {
       options.Authority = keycloakAuthority;
       options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();

         options.TokenValidationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
         {
             ValidateAudience = false,
             ValidateIssuer = true,
             ValidateLifetime = true,
             ValidateIssuerSigningKey = true,
             // Accept tokens issued via localhost (desktop), the Android emulator loopback
             // alias (mobile dev), and any configured container-network issuers.
              ValidIssuers = validIssuers.ToArray(),
             ClockSkew = TimeSpan.Zero,
             RoleClaimType = System.Security.Claims.ClaimTypes.Role
         };

       options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
       {
           OnAuthenticationFailed = context =>
           {
               var logger = context.HttpContext.RequestServices
                   .GetRequiredService<ILoggerFactory>()
                   .CreateLogger("Authentication");

               logger.LogWarning("JWT authentication failed: {ExceptionType}", context.Exception.GetType().Name);
               return Task.CompletedTask;
           },
OnTokenValidated = context =>
            {
                var logger = context.HttpContext.RequestServices
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Authentication");

                logger.LogDebug("JWT token validated successfully.");

                // With DefaultMapInboundClaims = false, Keycloak realm roles stay nested in the
                // "realm_access" claim — expand them into ClaimTypes.Role so [Authorize(Roles=...)] works.
                var identity = context.Principal?.Identity as System.Security.Claims.ClaimsIdentity;
                if (identity == null) return Task.CompletedTask;

                var realmAccessClaim = context.Principal!.FindFirst("realm_access");
                if (realmAccessClaim != null)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(realmAccessClaim.Value);
                    if (doc.RootElement.TryGetProperty("roles", out var roles))
                    {
                        foreach (var role in roles.EnumerateArray())
                        {
                            identity.AddClaim(new System.Security.Claims.Claim(
                                System.Security.Claims.ClaimTypes.Role, role.GetString() ?? ""));
                        }
                    }
                }

                return Task.CompletedTask;
            }
       };
   });

// CORS
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins("http://localhost:3000", "http://localhost:5173", "http://127.0.0.1:42069", "http://localhost:42069")
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

builder.Services.AddAuthorization();

// Logging
builder.Logging.ClearProviders();   
builder.Logging.AddConsole();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DriveOps.Infrastructure.Persistence.ApplicationDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    db.Database.Migrate();
    DriveOps.Infrastructure.Persistence.SeedData.SeedAsync(db, logger).GetAwaiter().GetResult();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("AllowFrontend");

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}


app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
