using FiapGames.Notifications.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace FiapGames.Notifications.Tests.Fixtures;

/// <summary>A real Postgres, started once per test collection, with every migration applied from an empty database.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public string? UnavailableReason { get; private set; }

    public string Host => _container!.Hostname;

    public int Port => _container!.GetMappedPublicPort(5432);

    public string ConnectionString => _container?.GetConnectionString() ?? throw new InvalidOperationException(UnavailableReason);

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();
            await _container.StartAsync();
            await using var db = NewContext();
            await db.Database.MigrateAsync();
        }
        catch (Exception ex)
        {
            UnavailableReason = "Docker/Postgres is not available for the integration tests: " + ex.Message;
        }
    }

    public NotificationsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<NotificationsDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public void SkipIfUnavailable() => Skip.If(UnavailableReason is not null, UnavailableReason);
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
