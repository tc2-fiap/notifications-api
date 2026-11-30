namespace FiapGames.Notifications.Api.Domain;

/// <summary>
/// One notification as notifications-function recorded it in DynamoDB. This service
/// only ever reads these — it no longer creates, claims or sends anything — so there is
/// no behaviour here, just the shape. Enum-like fields stay strings: the function owns
/// those vocabularies and this reader must not break when it adds a value.
/// </summary>
public sealed record NotificationRecord(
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
    DateTime CreatedAtUtc);
