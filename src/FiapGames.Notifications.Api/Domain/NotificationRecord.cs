namespace FiapGames.Notifications.Api.Domain;

/// <summary>
/// One notification as a read model, whichever processor produced it: notifications-function
/// (the Lambda, in DynamoDB) or this service's own local flow (PostgreSQL). Read-only: there is
/// no behaviour here, just the shape. Enum-like fields stay strings so a reader does not break
/// when a producer adds a value. <see cref="Source"/> says who processed it.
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
    DateTime CreatedAtUtc,
    string Source = NotificationRecord.LambdaSource)
{
    /// <summary>Processed by notifications-function on AWS (Lambda), stored in DynamoDB.</summary>
    public const string LambdaSource = "lambda";

    /// <summary>Processed by notifications-function on the local stand-in (the runner), stored in DynamoDB Local.</summary>
    public const string LambdaLocalSource = "lambda-local";

    /// <summary>Processed by this service's own consumers inside the cluster, stored in PostgreSQL.</summary>
    public const string LocalSource = "local";
}
