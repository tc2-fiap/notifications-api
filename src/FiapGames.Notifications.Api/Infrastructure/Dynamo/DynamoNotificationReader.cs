using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Api.Infrastructure.Dynamo;

/// <summary>
/// Read-only view over the table notifications-function writes. The item shape and the two
/// GSIs (by-created, by-order) are that repo's contract — see its template.yaml and
/// DynamoNotificationStore.ToItem. The IAM user behind this client can only GetItem/Query.
/// </summary>
public sealed class DynamoNotificationReader : INotificationReader
{
    public const string ByCreatedIndex = "by-created";
    public const string ByOrderIndex = "by-order";
    public const string ListPartition = "ALL";

    // DynamoDB has no OFFSET, so a page is cut from the matching set. That set is read in
    // full up to this cap, which is ample for an admin audit view of a coursework system;
    // beyond it the oldest rows are simply not listed (the total reports the cap).
    internal const int MaxListed = 2000;

    private readonly IAmazonDynamoDB _dynamo;
    private readonly string _table;

    public DynamoNotificationReader(IAmazonDynamoDB dynamo, string table)
    {
        _dynamo = dynamo;
        _table = table;
    }

    public async Task<IReadOnlyList<NotificationRecord>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var items = await QueryAllAsync(new QueryRequest
        {
            TableName = _table,
            IndexName = ByOrderIndex,
            KeyConditionExpression = "OrderId = :o",
            ExpressionAttributeValues = new() { [":o"] = new(orderId.ToString()) },
            ScanIndexForward = true
        }, MaxListed, cancellationToken);

        return items.Select(ToRecord).ToList();
    }

    public async Task<PagedResult<NotificationRecord>> GetAllAdminAsync(
        PagedRequest request, string? type, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, AttributeValue> { [":k"] = new(ListPartition) };
        var key = "ListKey = :k";

        // CreatedAtUtc is a fixed-width ISO-8601 UTC string, so a range on it is a range in time.
        if (from.HasValue && to.HasValue)
        {
            key += " AND CreatedAtUtc BETWEEN :from AND :to";
            values[":from"] = new(ToSortKey(from.Value));
            values[":to"] = new(ToSortKey(to.Value));
        }
        else if (from.HasValue)
        {
            key += " AND CreatedAtUtc >= :from";
            values[":from"] = new(ToSortKey(from.Value));
        }
        else if (to.HasValue)
        {
            key += " AND CreatedAtUtc <= :to";
            values[":to"] = new(ToSortKey(to.Value));
        }

        var filters = new List<string>();
        var names = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(type))
        {
            // #t/#s: Type and Status are DynamoDB reserved words.
            filters.Add("#t = :type");
            names["#t"] = "Type";
            values[":type"] = new(type);
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            filters.Add("#s = :status");
            names["#s"] = "Status";
            values[":status"] = new(status);
        }

        var query = new QueryRequest
        {
            TableName = _table,
            IndexName = ByCreatedIndex,
            KeyConditionExpression = key,
            ExpressionAttributeValues = values,
            ScanIndexForward = false
        };
        if (filters.Count > 0)
        {
            query.FilterExpression = string.Join(" AND ", filters);
            query.ExpressionAttributeNames = names;
        }

        var all = await QueryAllAsync(query, MaxListed, cancellationToken);
        var pageSize = request.PageSize ?? 10;
        var page = all.Skip(request.Skip).Take(pageSize).Select(ToRecord).ToList();

        return new PagedResult<NotificationRecord>(page, all.Count, request.Page ?? 1, pageSize);
    }

    private async Task<List<Dictionary<string, AttributeValue>>> QueryAllAsync(QueryRequest request, int max, CancellationToken cancellationToken)
    {
        var results = new List<Dictionary<string, AttributeValue>>();
        do
        {
            var response = await _dynamo.QueryAsync(request, cancellationToken);
            results.AddRange(response.Items);
            request.ExclusiveStartKey = response.LastEvaluatedKey is { Count: > 0 } ? response.LastEvaluatedKey : null;
        }
        while (request.ExclusiveStartKey is not null && results.Count < max);

        return results.Count > max ? results.GetRange(0, max) : results;
    }

    /// <summary>Same format the function writes: "O" round-trip UTC. A query-string date arrives Unspecified; treat it as UTC.</summary>
    internal static string ToSortKey(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        return utc.ToString("O", CultureInfo.InvariantCulture);
    }

    internal static NotificationRecord ToRecord(Dictionary<string, AttributeValue> item) => new(
        Guid.Parse(item["Id"].S),
        item["Type"].S,
        Guid.Parse(item["UserId"].S),
        item.TryGetValue("OrderId", out var orderId) ? Guid.Parse(orderId.S) : null,
        item["Recipient"].S,
        item["Subject"].S,
        item["Body"].S,
        item["Channel"].S,
        item["Status"].S,
        item.TryGetValue("ProviderRequestPayload", out var request) ? request.S : null,
        item.TryGetValue("ProviderResponsePayload", out var response) ? response.S : null,
        DateTime.Parse(item["CreatedAtUtc"].S, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        // Rows written before the attribute existed were all the Lambda's.
        item.TryGetValue("Source", out var source) && !string.IsNullOrEmpty(source.S) ? source.S : NotificationRecord.LambdaSource);
}
