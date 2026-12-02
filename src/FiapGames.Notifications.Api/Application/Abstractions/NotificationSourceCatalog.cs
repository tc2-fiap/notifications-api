using Amazon.Runtime;
using FiapGames.Notifications.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Api.Application.Abstractions;

/// <summary>State of one notification source, with a stable reason code the frontend translates into advice.</summary>
public sealed record NotificationSourceStatus(string Source, string Origin, string State, string? Reason, string? Detail, bool Processing = false)
{
    public const string Available = "available";
    public const string Disabled = "disabled";
    public const string Unreachable = "unreachable";

    // Reasons. "not-configured": this installation has no settings for the source (Detail names the missing one). The rest describe a
    // read that failed. Whether the source currently RECEIVES notifications is the separate Processing flag.
    public const string ReasonNotConfigured = "not-configured";
    public const string ReasonUnreachable = "unreachable";
    public const string ReasonAccessDenied = "access-denied";
    public const string ReasonTableMissing = "table-missing";
    public const string ReasonError = "error";
}

/// <summary>One source of notifications: its reader, or why there is none in this installation.</summary>
public sealed record NotificationSourceEntry(INotificationReader? Reader, string? Reason, string? Detail, bool Processing = false);

/// <summary>
/// The three places a notification can be processed and stored (local: this service and PostgreSQL; lambda-local: the function on
/// DynamoDB Local; lambda: the function on AWS), each with a reader when the installation has one. It answers "which sources work
/// and, if not, why", so the admin screen can explain an empty or missing tab instead of showing nothing.
/// </summary>
public sealed class NotificationSourceCatalog(IReadOnlyDictionary<string, NotificationSourceEntry> entries, TimeSpan? probeTimeout = null)
{
    public static readonly string[] Sources = [NotificationRecord.LocalSource, NotificationRecord.LambdaLocalSource, NotificationRecord.LambdaSource];

    private readonly TimeSpan _probeTimeout = probeTimeout ?? TimeSpan.FromSeconds(3);

    public bool IsKnown(string source) => entries.ContainsKey(source);

    /// <summary>The readers of every configured source, for callers that want "whatever exists".</summary>
    public IEnumerable<INotificationReader> Readers => entries.Values.Where(e => e.Reader is not null).Select(e => e.Reader!);

    /// <summary>Status of every source. Each reader gets one cheap read, with a timeout, so a dead dependency does not hang the page.</summary>
    public async Task<IReadOnlyList<NotificationSourceStatus>> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var statuses = new List<NotificationSourceStatus>();
        foreach (var source in Sources)
            statuses.Add(await ProbeAsync(source, cancellationToken));
        return statuses;
    }

    public async Task<NotificationSourceStatus> ProbeAsync(string source, CancellationToken cancellationToken = default)
    {
        var origin = NotificationRecord.OriginOf(source);
        var entry = entries[source];
        if (entry.Reader is null)
            return new NotificationSourceStatus(source, origin, NotificationSourceStatus.Disabled, entry.Reason, entry.Detail, entry.Processing);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_probeTimeout);
            await entry.Reader.GetAllAdminAsync(new PagedRequest { Page = 1, PageSize = 1 }, null, null, null, null, timeout.Token);
            return new NotificationSourceStatus(source, origin, NotificationSourceStatus.Available, null, null, entry.Processing);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var (reason, detail) = SourceFailure.Classify(ex);
            return new NotificationSourceStatus(source, origin, NotificationSourceStatus.Unreachable, reason, detail, entry.Processing);
        }
    }

    /// <summary>Reads one source. Returns null (with its status) when the source is not in use or cannot be read.</summary>
    public async Task<(PagedResult<NotificationRecord>? Page, NotificationSourceStatus? Problem)> ReadAsync(
        string source, PagedRequest request, string? type, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var entry = entries[source];
        var origin = NotificationRecord.OriginOf(source);
        if (entry.Reader is null)
            return (null, new NotificationSourceStatus(source, origin, NotificationSourceStatus.Disabled, entry.Reason, entry.Detail, entry.Processing));

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            return (await entry.Reader.GetAllAdminAsync(request, type, status, from, to, timeout.Token), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var (reason, detail) = SourceFailure.Classify(ex);
            return (null, new NotificationSourceStatus(source, origin, NotificationSourceStatus.Unreachable, reason, detail, entry.Processing));
        }
    }
}

/// <summary>Maps a failed read to a reason code and a short, safe description (the exception type, never its message).</summary>
public static class SourceFailure
{
    public static (string Reason, string Detail) Classify(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case OperationCanceledException:
                    return (NotificationSourceStatus.ReasonUnreachable, "timeout");
                case Amazon.DynamoDBv2.Model.ResourceNotFoundException:
                    return (NotificationSourceStatus.ReasonTableMissing, e.GetType().Name);
                case AmazonServiceException ase when IsAccessDenied(ase.ErrorCode):
                    return (NotificationSourceStatus.ReasonAccessDenied, ase.ErrorCode);
                case AmazonClientException ace when ace.Message.Contains("credentials", StringComparison.OrdinalIgnoreCase):
                    return (NotificationSourceStatus.ReasonAccessDenied, "NoCredentials");
                case Npgsql.PostgresException pg when pg.SqlState.StartsWith("28", StringComparison.Ordinal):
                    return (NotificationSourceStatus.ReasonAccessDenied, "PostgresAuthentication");
                case Npgsql.PostgresException { SqlState: "42P01" }:
                    return (NotificationSourceStatus.ReasonTableMissing, "PostgresUndefinedTable");
                case HttpRequestException or System.Net.Sockets.SocketException or IOException or Npgsql.NpgsqlException { InnerException: System.Net.Sockets.SocketException }:
                    return (NotificationSourceStatus.ReasonUnreachable, e.GetType().Name);
            }
        }

        return (NotificationSourceStatus.ReasonError, ex.GetType().Name);
    }

    private static bool IsAccessDenied(string? code) =>
        code is "AccessDeniedException" or "UnrecognizedClientException" or "InvalidSignatureException" or "ExpiredTokenException"
            or "InvalidClientTokenId" or "AccessDenied" or "MissingAuthenticationToken";
}

/// <summary>Registration wrappers so the two DynamoDB readers (AWS and DynamoDB Local) can live side by side in the container.</summary>
public sealed record AwsDynamoReader(INotificationReader Reader);

public sealed record LocalDynamoReader(INotificationReader Reader);
