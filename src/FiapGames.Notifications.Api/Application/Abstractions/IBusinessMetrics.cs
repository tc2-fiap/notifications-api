using FiapGames.Notifications.Api.Domain;

namespace FiapGames.Notifications.Api.Application.Abstractions;

/// <summary>
/// What the service counts for the "business" Grafana dashboard. The labels are a closed set (never an e-mail, a user id or an
/// order id), so the number of time series stays fixed. The Prometheus implementation lives in Infrastructure.
/// </summary>
public interface IBusinessMetrics
{
    /// <summary>
    /// Counts one notification processed LOCALLY by this service (processor <c>local</c> or <c>both</c>), with its final delivery status.
    /// The Lambda (notifications-function) processes in its own runtime and is not counted here.
    /// </summary>
    void NotificationProcessed(NotificationType type, DeliveryStatus status);
}
