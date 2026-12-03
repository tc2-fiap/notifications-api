using FiapGames.Notifications.Api.Domain;
using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Consumers;
using Amazon.DynamoDBv2;
using FiapGames.Notifications.Api.Endpoints;
using FiapGames.Notifications.Api.Infrastructure.Dynamo;
using FiapGames.Notifications.Api.Infrastructure.Email;
using FiapGames.Notifications.Api.Infrastructure.Persistence;
using FiapGames.Notifications.Api.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Prometheus;
using FiapGames.Shared.Infrastructure.Extensions;
using MassTransit;
using Serilog;
using Serilog.Formatting.Compact;

Log.Logger = new LoggerConfiguration()
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);

// Do not announce the web server ("Server: Kestrel") to every client (notes.md 110).
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(new CompactJsonFormatter()));

builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddGlobalExceptionHandling();

// Registered in every processor mode so /metrics always exists (the counter only moves when the local consumers run).
builder.Services.AddSingleton<IBusinessMetrics, PrometheusBusinessMetrics>();

// Who processes Welcome/purchase notifications is chosen by one setting,
// Notifications:Processor (env var Notifications__Processor):
//   local  - this service consumes the events from RabbitMQ, sends, and stores in PostgreSQL.
//   lambda - notifications-function (AWS Lambda) does, via sqs-bridge and SQS; this service
//            only reads what the Lambda stored in DynamoDB.
//   both   - both do (every event produces one notification from each), to compare them.
// Each notification carries a Source saying which one processed it: "local" (this service), "lambda" (the function on AWS) or
// "lambda-local" (the same function on the local SQS / DynamoDB stand-in).
var processor = (builder.Configuration["Notifications:Processor"] ?? "local").Trim().ToLowerInvariant();
if (processor is not ("local" or "lambda" or "both"))
    throw new InvalidOperationException($"Notifications:Processor must be local, lambda or both (got '{processor}').");
var useLocal = processor is "local" or "both";     // this service processes new notifications (and stores them in PostgreSQL)
var useLambda = processor is "lambda" or "both";   // the function processes them (Helm decides where it runs, see LambdaTarget)

// What can be READ is independent of who processes: each source below is readable whenever it is configured, so the admin screen
// can list the history of a source that is no longer receiving new notifications. Helm decides the processing path.
var postgresConfigured = !string.IsNullOrWhiteSpace(builder.Configuration["Postgres:Password"]);
var awsTable = builder.Configuration["Dynamo:NotificationsTable"];                 // DynamoDB on AWS (source "lambda")
var localDynamoUrl = builder.Configuration["DynamoLocal:ServiceUrl"];              // DynamoDB Local (source "lambda-local")
var localDynamoTable = builder.Configuration["DynamoLocal:NotificationsTable"];
var awsConfigured = !string.IsNullOrWhiteSpace(awsTable);
var localDynamoConfigured = !string.IsNullOrWhiteSpace(localDynamoUrl) && !string.IsNullOrWhiteSpace(localDynamoTable);

// Which Lambda variant receives the new notifications: Notifications:LambdaTarget (aws | local), set by Helm. Without it, the only
// variant that is configured, preferring AWS.
var configuredTarget = builder.Configuration["Notifications:LambdaTarget"];
var lambdaTarget = (string.IsNullOrWhiteSpace(configuredTarget) ? (awsConfigured || !localDynamoConfigured ? "aws" : "local") : configuredTarget).Trim().ToLowerInvariant();
if (lambdaTarget is not ("aws" or "local"))
    throw new InvalidOperationException($"Notifications:LambdaTarget must be aws or local (got '{lambdaTarget}').");

if (useLocal && !postgresConfigured)
    throw new InvalidOperationException("Postgres:Password is required when Notifications:Processor is local or both.");

if (postgresConfigured)
{
    var postgresConnectionString =
        $"Host={builder.Configuration["Postgres:Host"] ?? "localhost"};" +
        $"Port={builder.Configuration["Postgres:Port"] ?? "5432"};" +
        $"Database={builder.Configuration["Postgres:Database"] ?? "fiap_games"};" +
        $"Username={builder.Configuration["Postgres:Username"] ?? "notifications_role"};" +
        $"Password={builder.Configuration["Postgres:Password"]};" +
        $"Search Path={builder.Configuration["Postgres:SearchPath"] ?? "notifications"}";

    builder.Services.AddDbContext<NotificationsDbContext>(options => options.UseNpgsql(postgresConnectionString));
    builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
    builder.Services.AddScoped<IUserProjectionRepository, UserProjectionRepository>();
}

if (useLocal)
{
    // Strategy selected by configuration, mirroring payments-api's IPaymentGateway:
    // console is the default and the reliable demo signal; Resend is opt-in.
    switch (builder.Configuration["Email:Provider"] ?? "console")
    {
        case "resend":
            builder.Services.AddHttpClient<IEmailSender, ResendEmailSender>(client =>
            {
                client.BaseAddress = new Uri("https://api.resend.com/");
                client.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", builder.Configuration["Resend:ApiKey"]);
            });
            break;

        default:
            builder.Services.AddScoped<IEmailSender, ConsoleEmailSender>();
            break;
    }
}

// notifications-function (a Lambda, on AWS or its local stand-in) owns every write to its notifications table; this service only
// reads it, with an IAM user that can do GetItem/Query and nothing else. Credentials for AWS come from the standard
// AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY variables (a Kubernetes Secret) through the SDK's default chain.
if (awsConfigured)
{
    builder.Services.AddSingleton(_ =>
    {
        var config = new AmazonDynamoDBConfig { RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(builder.Configuration["Dynamo:Region"] ?? "us-east-2") };
        return new AwsDynamoReader(new DynamoNotificationReader(new AmazonDynamoDBClient(config), awsTable!));
    });
}

if (localDynamoConfigured)
{
    builder.Services.AddSingleton(_ =>
    {
        var config = new AmazonDynamoDBConfig
        {
            ServiceURL = localDynamoUrl,
            AuthenticationRegion = builder.Configuration["DynamoLocal:Region"] ?? "us-east-2"
        };
        return new LocalDynamoReader(new DynamoNotificationReader(new AmazonDynamoDBClient(new Amazon.Runtime.BasicAWSCredentials("test", "test"), config), localDynamoTable!));
    });
}

// The three notification sources: its reader when configured, or what to configure when not. "processing" says whether new
// notifications are being written there in the current mode (a source can be readable without being fed).
builder.Services.AddScoped(sp =>
{
    NotificationSourceEntry Entry(INotificationReader? reader, string detail, bool processing) =>
        reader is not null ? new(reader, null, null, processing) : new(null, NotificationSourceStatus.ReasonNotConfigured, detail, false);

    return new NotificationSourceCatalog(new Dictionary<string, NotificationSourceEntry>
    {
        [NotificationRecord.LocalSource] = Entry(
            postgresConfigured ? new PostgresNotificationReader(sp.GetRequiredService<INotificationRepository>()) : null,
            "Postgres:Password", useLocal),
        [NotificationRecord.LambdaLocalSource] = Entry(
            localDynamoConfigured ? sp.GetRequiredService<LocalDynamoReader>().Reader : null,
            "DynamoLocal:ServiceUrl", useLambda && lambdaTarget == "local"),
        [NotificationRecord.LambdaSource] = Entry(
            awsConfigured ? sp.GetRequiredService<AwsDynamoReader>().Reader : null,
            "Dynamo:NotificationsTable", useLambda && lambdaTarget == "aws"),
    });
});

// One INotificationReader for the places that want "whatever exists" (an order's notifications): every configured source, merged
// newest first, skipping a source that is down instead of failing the page.
builder.Services.AddScoped<INotificationReader>(sp =>
    new CompositeNotificationReader(sp.GetRequiredService<NotificationSourceCatalog>().Readers, tolerant: true));

// TokenRevokedEvent is consumed in every mode, so a logged-out admin token stops working
// here too (notes.md 84). The welcome/purchase consumers are only registered for the local flow.
builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<TokenRevokedConsumer>();
    if (useLocal)
    {
        x.AddConsumer<UserCreatedConsumer>();
        x.AddConsumer<PaymentProcessedConsumer>();
    }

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

        // Explicit, service-scoped endpoint names: MassTransit's default naming ignores the
        // namespace, which is unsafe once two services declare a same-named consumer for the
        // same event (see orders-api's Program.cs).
        if (useLocal)
        {
            cfg.ReceiveEndpoint("notifications-api-user-created", e => e.ConfigureConsumer<UserCreatedConsumer>(context));
            cfg.ReceiveEndpoint("notifications-api-payment-processed", e => e.ConfigureConsumer<PaymentProcessedConsumer>(context));
        }

        cfg.ReceiveEndpoint("notifications-api-token-revoked", e => e.ConfigureConsumer<TokenRevokedConsumer>(context));
    });
});

builder.Services.AddHealthChecks();

var app = builder.Build();

if (postgresConfigured)
{
    using var scope = app.Services.CreateScope();
    try
    {
        scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Database.Migrate();
    }
    catch (Exception ex) when (!useLocal)
    {
        // Only reading history from PostgreSQL: a database that is down must not stop the service; the sources endpoint reports it.
        app.Logger.LogWarning(ex, "PostgreSQL is not reachable; the local notifications source will be unavailable.");
    }
}

// Request metrics (rate, errors, latency) go first, outside the exception handler and
// before authentication, so 401/403 are counted. The /metrics endpoint is
// cluster-internal only: Kong has no route to it and a NetworkPolicy lets
// only Prometheus reach this pod's port.
app.UseHttpMetrics();

app.UseExceptionHandler();

app.UseSerilogRequestLogging();

// A write authenticated only by the session cookie must carry X-Requested-With (CSRF, notes.md 111).
app.UseCookieCsrfProtection();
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
app.MapMetrics();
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
