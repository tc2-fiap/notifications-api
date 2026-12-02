using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Api.Infrastructure.Persistence;

/// <summary>
/// Reads what this service's own local flow stored in PostgreSQL, as the same read model
/// the DynamoDB reader returns. Everything in this table was processed locally, so the
/// source is a constant, not a column.
/// </summary>
public sealed class PostgresNotificationReader : INotificationReader
{
    private readonly INotificationRepository _repository;

    public PostgresNotificationReader(INotificationRepository repository)
    {
        _repository = repository;
    }

    public async Task<IReadOnlyList<NotificationRecord>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        (await _repository.GetByOrderIdAsync(orderId, cancellationToken)).Select(ToRecord).ToList();

    public async Task<PagedResult<NotificationRecord>> GetAllAdminAsync(PagedRequest request, string? type, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var paged = await _repository.GetAllAdminAsync(request, type, status, from, to, cancellationToken);
        return new PagedResult<NotificationRecord>(paged.Items.Select(ToRecord).ToList(), paged.TotalCount, paged.Page, paged.PageSize);
    }

    internal static NotificationRecord ToRecord(Notification n) => new(
        n.Id,
        n.Type.ToString(),
        n.UserId,
        n.OrderId,
        n.Recipient,
        n.Subject,
        n.Body,
        n.Channel.ToString(),
        n.Status.ToString(),
        n.ProviderRequestPayload,
        n.ProviderResponsePayload,
        n.CreatedAtUtc,
        NotificationRecord.LocalSource);
}
