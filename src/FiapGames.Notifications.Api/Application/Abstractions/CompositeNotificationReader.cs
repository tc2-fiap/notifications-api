using FiapGames.Notifications.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Api.Application.Abstractions;

/// <summary>
/// Merges several readers into one list, newest first, for when both processors are on. To
/// return page N it asks each reader for its first N*pageSize rows, sorts them together and
/// slices; exact for the demo-scale data this service holds, and it makes no attempt to be
/// efficient for deep pages (PagedRequest caps a page at 100 rows, so past row 100 of each
/// store the merge is incomplete). The total is the sum of the readers' totals.
/// </summary>
public sealed class CompositeNotificationReader : INotificationReader
{
    private readonly IReadOnlyList<INotificationReader> _readers;
    private readonly bool _tolerant;

    /// <param name="tolerant">When true, a reader that throws is skipped (its rows are simply missing) instead of failing the whole read.</param>
    public CompositeNotificationReader(IEnumerable<INotificationReader> readers, bool tolerant = false)
    {
        _readers = readers.ToList();
        _tolerant = tolerant;
    }

    public async Task<IReadOnlyList<NotificationRecord>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var all = new List<NotificationRecord>();
        foreach (var reader in _readers)
        {
            try
            {
                all.AddRange(await reader.GetByOrderIdAsync(orderId, cancellationToken));
            }
            catch (Exception) when (_tolerant && !cancellationToken.IsCancellationRequested)
            {
            }
        }
        return all.OrderBy(n => n.CreatedAtUtc).ToList();
    }

    public async Task<PagedResult<NotificationRecord>> GetAllAdminAsync(PagedRequest request, string? type, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? 10;
        var window = new PagedRequest { Page = 1, PageSize = page * pageSize };

        var merged = new List<NotificationRecord>();
        long total = 0;
        foreach (var reader in _readers)
        {
            try
            {
                var part = await reader.GetAllAdminAsync(window, type, status, from, to, cancellationToken);
                merged.AddRange(part.Items);
                total += part.TotalCount;
            }
            catch (Exception) when (_tolerant && !cancellationToken.IsCancellationRequested)
            {
            }
        }

        var items = merged.OrderByDescending(n => n.CreatedAtUtc).Skip(request.Skip).Take(pageSize).ToList();
        return new PagedResult<NotificationRecord>(items, total, page, pageSize);
    }
}
