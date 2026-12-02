using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Api.Infrastructure.Dynamo;

namespace FiapGames.Notifications.Tests;

public class DynamoMappingTests
{
    [Fact]
    public void ToSortKey_TreatsAnUnspecifiedDateAsUtc_AndMatchesTheFunctionsFormat()
    {
        var key = DynamoNotificationReader.ToSortKey(new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Unspecified));

        Assert.Equal("2026-01-02T10:00:00.0000000Z", key);
    }

    [Fact]
    public void ToSortKey_ConvertsLocalToUtc()
    {
        var utc = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);

        Assert.Equal(DynamoNotificationReader.ToSortKey(utc), DynamoNotificationReader.ToSortKey(utc.ToLocalTime()));
    }

    [Fact]
    public void ToRecord_OptionalAttributesAreNull_WhenAbsent()
    {
        var id = Guid.NewGuid();
        var item = new Dictionary<string, AttributeValue>
        {
            ["Id"] = new(id.ToString()), ["Type"] = new("Welcome"), ["UserId"] = new(Guid.NewGuid().ToString()),
            ["Recipient"] = new("a@b.c"), ["Subject"] = new("s"), ["Body"] = new("b"), ["Channel"] = new("Console"),
            ["Status"] = new("Sent"), ["CreatedAtUtc"] = new("2026-01-01T10:00:00.0000000Z")
        };

        var record = DynamoNotificationReader.ToRecord(item);

        Assert.Equal(id, record.Id);
        Assert.Null(record.OrderId);
        Assert.Null(record.ProviderRequestPayload);
        Assert.Equal(DateTimeKind.Utc, record.CreatedAtUtc.Kind);
    }

    [Fact]
    public void ToRecord_SourceDefaultsToLambda_WhenTheAttributeIsAbsent()
    {
        var item = BaseItem();

        Assert.Equal("lambda", DynamoNotificationReader.ToRecord(item).Source);
    }

    [Fact]
    public void ToRecord_ReadsTheSourceAttribute()
    {
        var item = BaseItem();
        item["Source"] = new("lambda");

        Assert.Equal("lambda", DynamoNotificationReader.ToRecord(item).Source);
    }

    private static Dictionary<string, AttributeValue> BaseItem() => new()
    {
        ["Id"] = new(Guid.NewGuid().ToString()), ["Type"] = new("Welcome"), ["UserId"] = new(Guid.NewGuid().ToString()),
        ["Recipient"] = new("a@b.c"), ["Subject"] = new("s"), ["Body"] = new("b"), ["Channel"] = new("Console"),
        ["Status"] = new("Sent"), ["CreatedAtUtc"] = new("2026-01-01T10:00:00.0000000Z")
    };
}
