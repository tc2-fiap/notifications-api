using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using FiapGames.Notifications.Api.Infrastructure.Dynamo;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Tests;

/// <summary>
/// Against DynamoDB Local when DYNAMODB_ENDPOINT is set (docker run -p 8000:8000 amazon/dynamodb-local);
/// skipped otherwise. The table and the item literals below ARE the contract with
/// notifications-function (its template.yaml and DynamoNotificationStore.ToItem) — keep them in step.
/// </summary>
public class DynamoNotificationReaderTests : IAsyncLifetime
{
    private static readonly string? Endpoint = Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT");
    private readonly string _table = $"notifications-{Guid.NewGuid():N}";
    private AmazonDynamoDBClient? _client;
    private DynamoNotificationReader? _sut;

    private static readonly Guid OrderA = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        if (Endpoint is null)
            return;

        _client = new AmazonDynamoDBClient(new BasicAWSCredentials("test", "test"),
            new AmazonDynamoDBConfig { ServiceURL = Endpoint, AuthenticationRegion = "us-east-1" });

        await _client.CreateTableAsync(new CreateTableRequest
        {
            TableName = _table,
            BillingMode = BillingMode.PAY_PER_REQUEST,
            AttributeDefinitions =
            [
                new("DedupeKey", ScalarAttributeType.S), new("ListKey", ScalarAttributeType.S),
                new("CreatedAtUtc", ScalarAttributeType.S), new("OrderId", ScalarAttributeType.S)
            ],
            KeySchema = [new("DedupeKey", KeyType.HASH)],
            GlobalSecondaryIndexes =
            [
                new GlobalSecondaryIndex
                {
                    IndexName = "by-created",
                    KeySchema = [new("ListKey", KeyType.HASH), new("CreatedAtUtc", KeyType.RANGE)],
                    Projection = new Projection { ProjectionType = ProjectionType.ALL }
                },
                new GlobalSecondaryIndex
                {
                    IndexName = "by-order",
                    KeySchema = [new("OrderId", KeyType.HASH), new("CreatedAtUtc", KeyType.RANGE)],
                    Projection = new Projection { ProjectionType = ProjectionType.ALL }
                }
            ]
        });

        // 1 Welcome (no order), then two payment notifications for OrderA, then one failed payment for another order.
        await Put("user-created:u", "Welcome", "Sent", null, "2026-01-01T10:00:00.0000000Z");
        await Put($"payment-processed:{OrderA}", "PurchaseConfirmation", "Sent", OrderA, "2026-01-02T10:00:00.0000000Z");
        await Put($"payment-processed:{OrderA}:retry", "PurchaseConfirmation", "Failed", OrderA, "2026-01-03T10:00:00.0000000Z");
        await Put("payment-processed:other", "PaymentFailed", "Sent", Guid.NewGuid(), "2026-01-04T10:00:00.0000000Z");

        _sut = new DynamoNotificationReader(_client, _table);
    }

    private Task Put(string key, string type, string status, Guid? orderId, string createdAt)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["DedupeKey"] = new(key), ["Id"] = new(Guid.NewGuid().ToString()), ["Type"] = new(type),
            ["UserId"] = new(UserId.ToString()), ["Recipient"] = new("ana@example.com"), ["Subject"] = new("s"),
            ["Body"] = new("b"), ["Channel"] = new("Console"), ["Status"] = new(status),
            ["CreatedAtUtc"] = new(createdAt), ["ListKey"] = new("ALL"),
            ["ProviderRequestPayload"] = new("req")
        };
        if (orderId is { } o)
            item["OrderId"] = new(o.ToString());
        return _client!.PutItemAsync(_table, item);
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        return Task.CompletedTask;
    }

    [LiveDynamoFact]
    public async Task GetByOrderId_ReturnsOnlyThatOrder_OldestFirst()
    {
        var result = await _sut!.GetByOrderIdAsync(OrderA);

        Assert.Equal(2, result.Count);
        Assert.All(result, n => Assert.Equal(OrderA, n.OrderId));
        Assert.True(result[0].CreatedAtUtc < result[1].CreatedAtUtc);
        Assert.Equal("Sent", result[0].Status);
    }

    [LiveDynamoFact]
    public async Task GetByOrderId_ForAnOrderWithNothing_IsEmpty() =>
        Assert.Empty(await _sut!.GetByOrderIdAsync(Guid.NewGuid()));

    [LiveDynamoFact]
    public async Task GetAllAdmin_IsNewestFirstWithTheTotal()
    {
        var page = await _sut!.GetAllAdminAsync(new PagedRequest(), null, null, null, null);

        Assert.Equal(4, page.TotalCount);
        Assert.Equal(["PaymentFailed", "PurchaseConfirmation", "PurchaseConfirmation", "Welcome"], page.Items.Select(i => i.Type));
        Assert.Null(page.Items.Last().OrderId);
    }

    [LiveDynamoFact]
    public async Task GetAllAdmin_FiltersByTypeAndStatus()
    {
        var byType = await _sut!.GetAllAdminAsync(new PagedRequest(), "PurchaseConfirmation", null, null, null);
        var byBoth = await _sut.GetAllAdminAsync(new PagedRequest(), "PurchaseConfirmation", "Failed", null, null);

        Assert.Equal(2, byType.TotalCount);
        Assert.Equal(1, byBoth.TotalCount);
        Assert.Equal("Failed", byBoth.Items.Single().Status);
    }

    [LiveDynamoFact]
    public async Task GetAllAdmin_FiltersByTimeWindow_InclusiveAndUnspecifiedKindIsUtc()
    {
        // Query-string dates bind as DateTimeKind.Unspecified: they must be read as UTC.
        var from = new DateTime(2026, 1, 2, 10, 0, 0);
        var to = new DateTime(2026, 1, 3, 10, 0, 0);

        var window = await _sut!.GetAllAdminAsync(new PagedRequest(), null, null, from, to);
        var fromOnly = await _sut.GetAllAdminAsync(new PagedRequest(), null, null, from, null);
        var toOnly = await _sut.GetAllAdminAsync(new PagedRequest(), null, null, null, from);

        Assert.Equal(2, window.TotalCount);
        Assert.Equal(3, fromOnly.TotalCount);
        Assert.Equal(2, toOnly.TotalCount);
    }

    [LiveDynamoFact]
    public async Task GetAllAdmin_PagesFromTheMatchingSet()
    {
        var second = await _sut!.GetAllAdminAsync(new PagedRequest { Page = 2, PageSize = 3 }, null, null, null, null);

        Assert.Equal(4, second.TotalCount);
        Assert.Equal(2, second.TotalPages);
        var only = Assert.Single(second.Items);
        Assert.Equal("Welcome", only.Type);
    }
}

public sealed class LiveDynamoFactAttribute : FactAttribute
{
    public LiveDynamoFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT") is null)
            Skip = "Set DYNAMODB_ENDPOINT (e.g. http://localhost:8000, DynamoDB Local) to run.";
    }
}
