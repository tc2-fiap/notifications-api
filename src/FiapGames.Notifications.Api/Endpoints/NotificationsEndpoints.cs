using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Application.Dtos;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Api.Endpoints;

public static class NotificationsEndpoints
{
    public static IEndpointRouteBuilder MapNotificationsEndpoints(this IEndpointRouteBuilder endpoints, Func<IResult> getVersion)
    {
        endpoints.MapGet("/api/notifications", async (Guid orderId, INotificationReader reader, CancellationToken cancellationToken) =>
        {
            var notifications = await reader.GetByOrderIdAsync(orderId, cancellationToken);
            return Results.Ok(notifications.Select(NotificationResponse.FromRecord));
        })
        .WithTags("Notifications")
        .RequireAuthorization(p => p.RequireRole("Admin"));

        endpoints.MapGet("/api/notifications/admin", async (
            [AsParameters] PagedRequest request,
            string? type,
            string? status,
            DateTime? from,
            DateTime? to,
            INotificationReader reader,
            CancellationToken cancellationToken) =>
        {
            var paged = await reader.GetAllAdminAsync(request, type, status, from, to, cancellationToken);
            var items = paged.Items.Select(NotificationResponse.FromRecord).ToList();
            return Results.Ok(new PagedResult<NotificationResponse>(items, paged.TotalCount, paged.Page, paged.PageSize));
        })
        .WithTags("Notifications")
        .RequireAuthorization(p => p.RequireRole("Admin"));

        // Admin-dashboard-facing twin of the bare /version (see Program.cs):
        // same handler, reached via the Ingress like any other route here
        // instead of only via kubectl port-forward, gated to Admin.
        endpoints.MapGet("/api/notifications/version", getVersion)
        .WithTags("Notifications")
        .RequireAuthorization(p => p.RequireRole("Admin"));

        return endpoints;
    }
}
