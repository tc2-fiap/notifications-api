using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;
using NSubstitute;

namespace FiapGames.Notifications.Tests;

public class CompositeNotificationReaderTests
{
    private static NotificationRecord Record(string source, DateTime created, Guid? orderId = null) => new(
        Guid.NewGuid(), "Welcome", Guid.NewGuid(), orderId, "a@b.c", "s", "b", "Console", "Sent", null, null, created, source);

    private static INotificationReader Reader(params NotificationRecord[] rows)
    {
        var reader = Substitute.For<INotificationReader>();
        reader.GetAllAdminAsync(Arg.Any<PagedRequest>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new PagedResult<NotificationRecord>(rows.OrderByDescending(r => r.CreatedAtUtc).ToList(), rows.Length, 1, 10));
        reader.GetByOrderIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(rows.ToList());
        return reader;
    }

    [Fact]
    public async Task List_MergesBothSources_NewestFirst_AndSumsTheTotals()
    {
        var t0 = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var local = Reader(Record("local", t0.AddMinutes(2)), Record("local", t0));
        var lambda = Reader(Record("lambda", t0.AddMinutes(1)));

        var result = await new CompositeNotificationReader([local, lambda])
            .GetAllAdminAsync(new PagedRequest(), null, null, null, null);

        Assert.Equal(3, result.TotalCount);
        Assert.Equal(["local", "lambda", "local"], result.Items.Select(i => i.Source));
    }

    [Fact]
    public async Task List_SlicesTheRequestedPage_AfterMerging()
    {
        var t0 = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var local = Reader(Record("local", t0.AddMinutes(3)), Record("local", t0.AddMinutes(1)));
        var lambda = Reader(Record("lambda", t0.AddMinutes(2)), Record("lambda", t0));

        var result = await new CompositeNotificationReader([local, lambda])
            .GetAllAdminAsync(new PagedRequest { Page = 2, PageSize = 2 }, null, null, null, null);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal([t0.AddMinutes(1), t0], result.Items.Select(i => i.CreatedAtUtc));
    }

    [Fact]
    public async Task ByOrder_MergesBothSources_OldestFirst()
    {
        var order = Guid.NewGuid();
        var t0 = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var local = Reader(Record("local", t0.AddMinutes(1), order));
        var lambda = Reader(Record("lambda", t0, order));

        var result = await new CompositeNotificationReader([local, lambda]).GetByOrderIdAsync(order);

        Assert.Equal(["lambda", "local"], result.Select(r => r.Source));
    }
}
