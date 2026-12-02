using FiapGames.Notifications.Api.Domain;

namespace FiapGames.Notifications.Api.Application.Dtos;

public sealed record NotificationResponse(
    Guid Id,
    string Type,
    Guid UserId,
    Guid? OrderId,
    string Recipient,
    string Subject,
    string Body,
    string Channel,
    string Status,
    string? ProviderRequestPayload,
    string? ProviderResponsePayload,
    DateTime CreatedAtUtc,
    string Source,
    string Origin)
{
    public static NotificationResponse FromRecord(NotificationRecord n) => new(
        n.Id,
        n.Type,
        n.UserId,
        n.OrderId,
        n.Recipient,
        n.Subject,
        n.Body,
        n.Channel,
        n.Status,
        n.ProviderRequestPayload,
        n.ProviderResponsePayload,
        n.CreatedAtUtc,
        n.Source,
        NotificationRecord.OriginOf(n.Source));
}
