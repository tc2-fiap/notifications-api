using FiapGames.Notifications.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Api.Application.Abstractions;

public interface INotificationReader
{
    /// <summary>One order's notifications, oldest first.</summary>
    Task<IReadOnlyList<NotificationRecord>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>Every notification, newest first, optionally filtered by type, status and a creation-time window.</summary>
    Task<PagedResult<NotificationRecord>> GetAllAdminAsync(PagedRequest request, string? type, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
}
