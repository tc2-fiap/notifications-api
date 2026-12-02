using System.Net.Http.Headers;
using System.Security.Cryptography;
using FiapGames.Notifications.Api.Consumers;
using FiapGames.Shared.Infrastructure.Auth;
using FiapGames.Shared.Infrastructure.Settings;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FiapGames.Notifications.Tests.Fixtures;

/// <summary>
/// The real notifications-api (Program.cs, endpoints, authentication, migrations) in memory, in one of its three processor
/// modes. RabbitMQ is replaced by MassTransit's in-memory harness; Postgres and DynamoDB Local are real.
/// </summary>
public sealed class NotificationsApiFactory : WebApplicationFactory<Program>
{
    private readonly string _processor;
    private readonly PostgresFixture? _postgres;
    private readonly string? _dynamoEndpoint;
    private readonly string? _dynamoTable;
    private readonly string _privatePem;
    private readonly string _publicPem;

    public NotificationsApiFactory(string processor, PostgresFixture? postgres = null, string? dynamoEndpoint = null, string? dynamoTable = null)
    {
        _processor = processor;
        _postgres = postgres;
        _dynamoEndpoint = dynamoEndpoint;
        _dynamoTable = dynamoTable;
        using var rsa = RSA.Create(2048);
        _privatePem = rsa.ExportPkcs8PrivateKeyPem();
        _publicPem = rsa.ExportSubjectPublicKeyInfoPem();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var local = _processor is "local" or "both";

        builder.UseEnvironment("Production");
        builder.UseSetting("Notifications:Processor", _processor);
        builder.UseSetting("Jwt:PublicKeyPem", _publicPem);
        builder.UseSetting("Jwt:PrivateKeyPem", _privatePem);
        builder.UseSetting("Jwt:Issuer", "FiapGames");
        builder.UseSetting("Jwt:Audience", "FiapGames.Client");

        if (_postgres is not null)
        {
            builder.UseSetting("Postgres:Host", _postgres.Host);
            builder.UseSetting("Postgres:Port", _postgres.Port.ToString());
            builder.UseSetting("Postgres:Database", "postgres");
            builder.UseSetting("Postgres:Username", "postgres");
            builder.UseSetting("Postgres:Password", "postgres");
            builder.UseSetting("Postgres:SearchPath", "public");
        }

        if (_dynamoEndpoint is not null)
        {
            // The factory's DynamoDB is DynamoDB Local, i.e. the "lambda-local" source.
            builder.UseSetting("DynamoLocal:NotificationsTable", _dynamoTable);
            builder.UseSetting("DynamoLocal:ServiceUrl", _dynamoEndpoint);
            builder.UseSetting("DynamoLocal:Region", "us-east-1");
        }

        builder.ConfigureTestServices(services =>
        {
            var mt = services.Where(d =>
                (d.ServiceType.Assembly.GetName().Name?.StartsWith("MassTransit", StringComparison.Ordinal) ?? false)
                || (d.ImplementationType?.Assembly.GetName().Name?.StartsWith("MassTransit", StringComparison.Ordinal) ?? false)).ToList();
            foreach (var descriptor in mt)
                services.Remove(descriptor);

            services.AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<TokenRevokedConsumer>();
                if (local)
                {
                    x.AddConsumer<UserCreatedConsumer>();
                    x.AddConsumer<PaymentProcessedConsumer>();
                }
            });
        });
    }

    public string Token(Guid userId, string role = "Player")
    {
        var settings = Options.Create(new JwtSettings
        {
            PrivateKeyPem = _privatePem, PublicKeyPem = _publicPem, Issuer = "FiapGames", Audience = "FiapGames.Client", ExpiryMinutes = 30
        });
        return new JwtTokenService(settings).GenerateToken(userId, $"{userId:N}@test.local", role);
    }

    public HttpClient ClientFor(string role)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(Guid.NewGuid(), role));
        return client;
    }
}
