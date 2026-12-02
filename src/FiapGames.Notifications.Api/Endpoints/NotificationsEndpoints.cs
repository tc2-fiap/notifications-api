using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Application.Dtos;
using FiapGames.Notifications.Api.Domain;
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

        // Every notification, or only one source's with ?source=local|lambda-local|lambda. A source this installation does not read
        // answers 409 and one that cannot be read right now 503, both with the reason code the admin screen turns into advice.
        endpoints.MapGet("/api/notifications/admin", async (
            [AsParameters] PagedRequest request,
            string? type,
            string? status,
            string? source,
            DateTime? from,
            DateTime? to,
            INotificationReader reader,
            NotificationSourceCatalog catalog,
            CancellationToken cancellationToken) =>
        {
            PagedResult<NotificationRecord> paged;
            if (string.IsNullOrWhiteSpace(source))
            {
                paged = await reader.GetAllAdminAsync(request, type, status, from, to, cancellationToken);
            }
            else
            {
                if (!catalog.IsKnown(source))
                    return Results.BadRequest(new { error = $"source must be one of: {string.Join(", ", NotificationSourceCatalog.Sources)}" });

                var (page, problem) = await catalog.ReadAsync(source, request, type, status, from, to, cancellationToken);
                if (problem is not null)
                {
                    return Results.Problem(
                        title: $"Notification source '{source}' is not available",
                        statusCode: problem.State == NotificationSourceStatus.Disabled ? StatusCodes.Status409Conflict : StatusCodes.Status503ServiceUnavailable,
                        extensions: new Dictionary<string, object?> { ["source"] = problem.Source, ["reason"] = problem.Reason, ["detail"] = problem.Detail });
                }
                paged = page!;
            }

            var items = paged.Items.Select(NotificationResponse.FromRecord).ToList();
            return Results.Ok(new PagedResult<NotificationResponse>(items, paged.TotalCount, paged.Page, paged.PageSize));
        })
        .WithTags("Notifications")
        .RequireAuthorization(p => p.RequireRole("Admin"));

        // Which of the three sources work in this installation and, when one does not, why (a reason code, see NotificationSourceStatus).
        endpoints.MapGet("/api/notifications/admin/sources", async (NotificationSourceCatalog catalog, CancellationToken cancellationToken) =>
            Results.Ok(await catalog.GetStatusAsync(cancellationToken)))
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
