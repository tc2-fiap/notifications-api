using FiapGames.Notifications.Api.Domain;
using FiapGames.Notifications.Api.Infrastructure.Persistence;
using FiapGames.Notifications.Tests.Fixtures;
using FiapGames.Shared.Kernel.Pagination;
using Microsoft.EntityFrameworkCore;

namespace FiapGames.Notifications.Tests;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public class NotificationRepositoryIntegrationTests(PostgresFixture postgres)
{
    private static Notification Claimed(string key, NotificationType type, Guid user, Guid? order) =>
        new(key, type, user, order, "ana@example.com");

    [SkippableFact]
    public async Task Migrations_apply_from_scratch()
    {
        postgres.SkipIfUnavailable();
        await using var db = postgres.NewContext();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [SkippableFact]
    public async Task The_same_dedupe_key_can_be_claimed_only_once()
    {
        postgres.SkipIfUnavailable();
        var key = $"user-created:{Guid.NewGuid()}";

        await using var first = postgres.NewContext();
        Assert.True(await new NotificationRepository(first).TryClaimAsync(Claimed(key, NotificationType.Welcome, Guid.NewGuid(), null)));

        await using var second = postgres.NewContext();
        Assert.False(await new NotificationRepository(second).TryClaimAsync(Claimed(key, NotificationType.Welcome, Guid.NewGuid(), null)));
    }

    [SkippableFact]
    public async Task A_claimed_notification_is_completed_and_listed_by_order_and_for_admins()
    {
        postgres.SkipIfUnavailable();
        var order = Guid.NewGuid(); var user = Guid.NewGuid();
        var notification = Claimed($"payment-processed:{order}", NotificationType.PurchaseConfirmation, user, order);

        await using (var db = postgres.NewContext())
        {
            var repo = new NotificationRepository(db);
            Assert.True(await repo.TryClaimAsync(notification));
            notification.Complete("Subject", "Body", DeliveryChannel.Console, DeliveryStatus.Sent, "req", "res");
            Assert.True(await repo.SaveChangesAsync());
        }

        await using var read = postgres.NewContext();
        var reader = new NotificationRepository(read);
        var byOrder = await reader.GetByOrderIdAsync(order);
        Assert.Equal("Subject", Assert.Single(byOrder).Subject);

        var admin = await reader.GetAllAdminAsync(new PagedRequest(), "PurchaseConfirmation", "Sent",
            DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));
        Assert.Contains(admin.Items, n => n.OrderId == order);
        Assert.DoesNotContain(admin.Items, n => n.Type != NotificationType.PurchaseConfirmation);
    }

    [SkippableFact]
    public async Task User_projections_are_created_then_updated()
    {
        postgres.SkipIfUnavailable();
        var user = Guid.NewGuid();

        await using (var db = postgres.NewContext())
        {
            Assert.Null(await new UserProjectionRepository(db).GetAsync(user));
            await new UserProjectionRepository(db).UpsertAsync(user, "Ana", "ana@example.com");
        }

        await using (var db = postgres.NewContext())
            await new UserProjectionRepository(db).UpsertAsync(user, "Ana Souza", "ana.souza@example.com");

        await using var check = postgres.NewContext();
        var projection = await new UserProjectionRepository(check).GetAsync(user);
        Assert.Equal("Ana Souza", projection!.Name);
        Assert.Equal("ana.souza@example.com", projection.Email);
    }
}
