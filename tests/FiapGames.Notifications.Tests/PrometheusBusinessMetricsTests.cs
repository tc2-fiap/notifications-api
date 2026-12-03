using System.Text;
using FiapGames.Notifications.Api.Domain;
using FiapGames.Notifications.Api.Infrastructure.Telemetry;
using Prometheus;

namespace FiapGames.Notifications.Tests;

public class PrometheusBusinessMetricsTests
{
    private static async Task<string> Export(CollectorRegistry registry)
    {
        using var stream = new MemoryStream();
        await registry.CollectAndExportAsTextAsync(stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static (PrometheusBusinessMetrics Metrics, CollectorRegistry Registry) Create()
    {
        var registry = Metrics.NewCustomRegistry();
        return (new PrometheusBusinessMetrics(Metrics.WithCustomRegistry(registry)), registry);
    }

    [Fact]
    public async Task Every_series_exists_at_zero_before_the_first_event()
    {
        var (_, registry) = Create();

        var text = await Export(registry);

        foreach (var type in Enum.GetValues<NotificationType>())
            foreach (var status in Enum.GetValues<DeliveryStatus>())
                Assert.Contains($"fiapgames_notifications_total{{type=\"{PrometheusBusinessMetrics.Label(type)}\",status=\"{PrometheusBusinessMetrics.Label(status)}\"}} 0", text);
    }

    [Fact]
    public async Task An_event_increments_only_its_own_series()
    {
        var (metrics, registry) = Create();

        metrics.NotificationProcessed(NotificationType.Welcome, DeliveryStatus.Sent);
        metrics.NotificationProcessed(NotificationType.Welcome, DeliveryStatus.Sent);
        metrics.NotificationProcessed(NotificationType.PaymentFailed, DeliveryStatus.Failed);

        var text = await Export(registry);
        Assert.Contains("fiapgames_notifications_total{type=\"welcome\",status=\"sent\"} 2", text);
        Assert.Contains("fiapgames_notifications_total{type=\"payment_failed\",status=\"failed\"} 1", text);
        Assert.Contains("fiapgames_notifications_total{type=\"welcome\",status=\"failed\"} 0", text);
        Assert.Contains("fiapgames_notifications_total{type=\"purchase_confirmation\",status=\"sent\"} 0", text);
    }

    [Fact]
    public void Labels_are_distinct_snake_case_and_carry_no_user_data()
    {
        var types = Enum.GetValues<NotificationType>().Select(PrometheusBusinessMetrics.Label).ToList();
        var statuses = Enum.GetValues<DeliveryStatus>().Select(PrometheusBusinessMetrics.Label).ToList();

        Assert.All(types.Concat(statuses), l => Assert.Matches("^[a-z_]+$", l));
        Assert.Equal(types.Count, types.Distinct().Count());
        Assert.Equal(statuses.Count, statuses.Distinct().Count());
    }
}
