using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Domain;
using FiapGames.Notifications.Api.Infrastructure.Persistence;
using FiapGames.Shared.Kernel.Pagination;
using NSubstitute;

namespace FiapGames.Notifications.Tests;

public class PostgresNotificationReaderTests
{
    private static Notification Sent(Guid? orderId)
    {
        var n = new Notification("k", NotificationType.PurchaseConfirmation, Guid.NewGuid(), orderId, "a@b.c");
        n.Complete("subject", "body", DeliveryChannel.Console, DeliveryStatus.Sent, null, null);
        return n;
    }

    [Fact]
    public async Task ByOrder_MapsToTheReadModel_WithTheLocalSource()
    {
        var order = Guid.NewGuid();
        var repository = Substitute.For<INotificationRepository>();
        repository.GetByOrderIdAsync(order, Arg.Any<CancellationToken>()).Returns(new[] { Sent(order) });

        var result = await new PostgresNotificationReader(repository).GetByOrderIdAsync(order);

        var row = Assert.Single(result);
        Assert.Equal("local", row.Source);
        Assert.Equal("PurchaseConfirmation", row.Type);
        Assert.Equal("Console", row.Channel);
        Assert.Equal("Sent", row.Status);
        Assert.Equal(order, row.OrderId);
    }

    [Fact]
    public async Task List_KeepsThePagingOfTheRepository_AndMarksEveryRowLocal()
    {
        var repository = Substitute.For<INotificationRepository>();
        repository.GetAllAdminAsync(Arg.Any<PagedRequest>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new PagedResult<Notification>(new[] { Sent(null), Sent(null) }, 7, 2, 2));

        var result = await new PostgresNotificationReader(repository).GetAllAdminAsync(new PagedRequest { Page = 2, PageSize = 2 }, null, null, null, null);

        Assert.Equal(7, result.TotalCount);
        Assert.Equal(2, result.Page);
        Assert.All(result.Items, i => Assert.Equal("local", i.Source));
    }
}
