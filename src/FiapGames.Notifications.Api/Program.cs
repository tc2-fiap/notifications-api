using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Consumers;
using Amazon.DynamoDBv2;
using FiapGames.Notifications.Api.Endpoints;
using FiapGames.Notifications.Api.Infrastructure.Dynamo;
using FiapGames.Notifications.Api.Infrastructure.Email;
using FiapGames.Notifications.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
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
var useLocal = processor is "local" or "both";
var useLambda = processor is "lambda" or "both";

if (useLocal)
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

if (useLambda)
{
    // notifications-function (a Lambda) owns every write to the notifications table; this
    // service only reads it, with an IAM user that can do GetItem/Query and nothing else.
    // Credentials come from the standard AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY variables
    // (a Kubernetes Secret) through the SDK's default chain.
    var notificationsTable = builder.Configuration["Dynamo:NotificationsTable"];
    if (string.IsNullOrWhiteSpace(notificationsTable))
        throw new InvalidOperationException("Dynamo:NotificationsTable is required when Notifications:Processor is lambda or both (the notifications-function stack's NotificationsTableName output).");

    builder.Services.AddSingleton<IAmazonDynamoDB>(_ =>
    {
        var config = new AmazonDynamoDBConfig();
        var serviceUrl = builder.Configuration["Dynamo:ServiceUrl"];
        if (!string.IsNullOrWhiteSpace(serviceUrl))
        {
            // Only for local testing against DynamoDB Local.
            config.ServiceURL = serviceUrl;
            config.AuthenticationRegion = builder.Configuration["Dynamo:Region"] ?? "us-east-2";
            return new AmazonDynamoDBClient(new Amazon.Runtime.BasicAWSCredentials("test", "test"), config);
        }

        config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(builder.Configuration["Dynamo:Region"] ?? "us-east-2");
        return new AmazonDynamoDBClient(config);
    });
    builder.Services.AddSingleton(sp => new DynamoNotificationReader(sp.GetRequiredService<IAmazonDynamoDB>(), notificationsTable));
}

// One INotificationReader whatever the mode: the Postgres reader (local), the DynamoDB reader
// (lambda), or both merged, newest first.
builder.Services.AddScoped<INotificationReader>(sp =>
{
    var readers = new List<INotificationReader>();
    if (useLocal) readers.Add(new PostgresNotificationReader(sp.GetRequiredService<INotificationRepository>()));
    if (useLambda) readers.Add(sp.GetRequiredService<DynamoNotificationReader>());
    return readers.Count == 1 ? readers[0] : new CompositeNotificationReader(readers);
});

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

if (useLocal)
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Database.Migrate();
}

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
