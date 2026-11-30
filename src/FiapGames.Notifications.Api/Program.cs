using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Consumers;
using Amazon.DynamoDBv2;
using FiapGames.Notifications.Api.Endpoints;
using FiapGames.Notifications.Api.Infrastructure.Dynamo;
using FiapGames.Shared.Infrastructure.Extensions;
using MassTransit;
using Serilog;
using Serilog.Formatting.Compact;

Log.Logger = new LoggerConfiguration()
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter()));

builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddGlobalExceptionHandling();

// notifications-function (a Lambda) owns every write to the notifications table; this
// service only reads it, with an IAM user that can do GetItem/Query and nothing else.
// Credentials come from the standard AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY variables
// (a Kubernetes Secret) through the SDK's default chain.
var notificationsTable = builder.Configuration["Dynamo:NotificationsTable"];
if (string.IsNullOrWhiteSpace(notificationsTable))
    throw new InvalidOperationException("Dynamo:NotificationsTable is required (the notifications-function stack's NotificationsTableName output).");

builder.Services.AddSingleton<IAmazonDynamoDB>(_ =>
{
    var config = new AmazonDynamoDBConfig();
    var serviceUrl = builder.Configuration["Dynamo:ServiceUrl"];
    if (!string.IsNullOrWhiteSpace(serviceUrl))
    {
        // Only for local testing against DynamoDB Local.
        config.ServiceURL = serviceUrl;
        config.AuthenticationRegion = builder.Configuration["Dynamo:Region"] ?? "us-east-1";
        return new AmazonDynamoDBClient(new Amazon.Runtime.BasicAWSCredentials("test", "test"), config);
    }

    config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(builder.Configuration["Dynamo:Region"] ?? "us-east-1");
    return new AmazonDynamoDBClient(config);
});
builder.Services.AddSingleton<INotificationReader>(sp =>
    new DynamoNotificationReader(sp.GetRequiredService<IAmazonDynamoDB>(), notificationsTable));

// The one RabbitMQ consumer left: TokenRevokedEvent, so a logged-out admin token stops
// working here too (notes.md 84). Welcome/purchase emails no longer pass through this
// service at all — see notifications-function.
builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<TokenRevokedConsumer>();

    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(
            builder.Configuration["RabbitMq:Host"] ?? "localhost",
            builder.Configuration["RabbitMq:VirtualHost"] ?? "/",
            h =>
            {
                h.Username(builder.Configuration["RabbitMq:Username"] ?? "guest");
                h.Password(builder.Configuration["RabbitMq:Password"] ?? "guest");
            });

        // Explicit, service-scoped endpoint names — see orders-api's
        // Program.cs for why relying on MassTransit's default naming
        // (which ignores the namespace) is unsafe once two services
        // declare a same-named consumer class for the same event.
        cfg.ReceiveEndpoint("notifications-api-token-revoked", e =>
        {
            e.ConfigureConsumer<TokenRevokedConsumer>(context);
        });
    });
});

builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseExceptionHandler();

app.UseSerilogRequestLogging();

app.UseAuthentication();
app.UseAuthorization();

// Shared by two routes below: the bare /version (unauthenticated, reached
// only via kubectl port-forward — not under /api/* so the Ingress can't
// route to it) and /api/notifications/version (Admin-gated, reached
// through the Ingress like any other route — the admin dashboard's source
// for this). Same handler, not duplicated logic, registered at two paths
// because nothing else makes the unauthenticated one reachable from a browser.
static IResult GetVersion()
{
    var (sha, buildTime) = FiapGames.Shared.Infrastructure.BuildInfo.Read();
    return Results.Ok(new { sha, buildTime });
}

app.MapHealthChecks("/health");
app.MapGet("/version", GetVersion);

app.MapNotificationsEndpoints(GetVersion);

try
{
    app.Run();
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program;
