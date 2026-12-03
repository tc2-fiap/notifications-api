using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Domain;
using Prometheus;

namespace FiapGames.Notifications.Api.Infrastructure.Telemetry;

/// <summary>Counters exposed on /metrics (scraped by Prometheus, shown on the Grafana business dashboard).</summary>
public sealed class PrometheusBusinessMetrics : IBusinessMetrics
{
    private readonly Counter _notifications;

    // A registry can be passed in so tests read their own counters; the application uses the default one (the one /metrics serves).
    public PrometheusBusinessMetrics(IMetricFactory? factory = null)
    {
        factory ??= Metrics.DefaultFactory;

        _notifications = factory.CreateCounter(
            "fiapgames_notifications_total",
            "Notifications processed locally by notifications-api, by type and delivery status (the Lambda is not counted here).",
            new CounterConfiguration { LabelNames = ["type", "status"] });

        // Every series exists from the first scrape, at zero, so rate() and "no notifications yet" both work.
        foreach (var type in Enum.GetValues<NotificationType>())
            foreach (var status in Enum.GetValues<DeliveryStatus>())
                _notifications.WithLabels(Label(type), Label(status)).Publish();
    }

    public void NotificationProcessed(NotificationType type, DeliveryStatus status) =>
        _notifications.WithLabels(Label(type), Label(status)).Inc();

    public static string Label(NotificationType type) => type switch
    {
        NotificationType.Welcome => "welcome",
        NotificationType.PurchaseConfirmation => "purchase_confirmation",
        NotificationType.PaymentFailed => "payment_failed",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    public static string Label(DeliveryStatus status) => status switch
    {
        DeliveryStatus.Pending => "pending",
        DeliveryStatus.Sent => "sent",
        DeliveryStatus.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };
}
