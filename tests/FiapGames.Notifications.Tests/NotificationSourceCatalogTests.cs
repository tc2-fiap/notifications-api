using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Api.Application.Abstractions;
using FiapGames.Notifications.Api.Domain;
using FiapGames.Shared.Kernel.Pagination;

namespace FiapGames.Notifications.Tests;

public class NotificationSourceCatalogTests
{
    private sealed class FakeReader(Func<PagedResult<NotificationRecord>> read) : INotificationReader
    {
        public Task<IReadOnlyList<NotificationRecord>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NotificationRecord>>([]);

        public Task<PagedResult<NotificationRecord>> GetAllAdminAsync(PagedRequest request, string? type, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
            Task.FromResult(read());
    }

    private sealed class HangingReader : INotificationReader
    {
        public Task<IReadOnlyList<NotificationRecord>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NotificationRecord>>([]);

        public async Task<PagedResult<NotificationRecord>> GetAllAdminAsync(PagedRequest request, string? type, string? status, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private static PagedResult<NotificationRecord> Empty() => new([], 0, 1, 1);

    private static NotificationSourceCatalog Catalog(NotificationSourceEntry local, NotificationSourceEntry lambdaLocal, NotificationSourceEntry lambda, TimeSpan? timeout = null) =>
        new(new Dictionary<string, NotificationSourceEntry>
        {
            [NotificationRecord.LocalSource] = local,
            [NotificationRecord.LambdaLocalSource] = lambdaLocal,
            [NotificationRecord.LambdaSource] = lambda
        }, timeout);

    private static NotificationSourceEntry Off(string reason, string detail) => new(null, reason, detail);

    [Fact]
    public async Task A_source_can_be_readable_without_receiving_new_notifications()
    {
        var catalog = Catalog(
            new(new FakeReader(Empty), null, null, Processing: false),
            new(new FakeReader(Empty), null, null, Processing: true),
            Off(NotificationSourceStatus.ReasonNotConfigured, "Dynamo:NotificationsTable"));

        var statuses = await catalog.GetStatusAsync();

        Assert.Equal(NotificationSourceStatus.Available, statuses[0].State);
        Assert.False(statuses[0].Processing); // history of a source the current mode no longer feeds
        Assert.True(statuses[1].Processing);
    }

    [Fact]
    public async Task The_readers_property_lists_only_the_configured_sources()
    {
        var catalog = Catalog(
            new(new FakeReader(Empty), null, null),
            Off(NotificationSourceStatus.ReasonNotConfigured, "x"),
            new(new FakeReader(Empty), null, null));

        Assert.Equal(2, catalog.Readers.Count());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_reader_that_answers_is_available_and_one_without_a_reader_says_why()
    {
        var catalog = Catalog(
            new(new FakeReader(Empty), null, null),
            Off(NotificationSourceStatus.ReasonNotConfigured, "processor=local"),
            Off(NotificationSourceStatus.ReasonNotConfigured, "processor=local"));

        var statuses = await catalog.GetStatusAsync();

        Assert.Equal(["local", "lambda-local", "lambda"], statuses.Select(s => s.Source));
        Assert.Equal(NotificationSourceStatus.Available, statuses[0].State);
        Assert.Equal(NotificationSourceStatus.Disabled, statuses[1].State);
        Assert.Equal("not-configured", statuses[1].Reason);
        Assert.Equal("processor=local", statuses[1].Detail);
        Assert.Equal(["notifications-api", "notifications-function", "notifications-function"], statuses.Select(s => s.Origin));
    }

    [Fact]
    public async Task A_reader_that_throws_is_unreachable_with_a_classified_reason()
    {
        var catalog = Catalog(
            Off(NotificationSourceStatus.ReasonNotConfigured, "DynamoLocal:ServiceUrl"),
            new(new FakeReader(() => throw new HttpRequestException("connection refused")), null, null),
            Off(NotificationSourceStatus.ReasonNotConfigured, "Dynamo:NotificationsTable"));

        var lambdaLocal = (await catalog.GetStatusAsync())[1];

        Assert.Equal(NotificationSourceStatus.Unreachable, lambdaLocal.State);
        Assert.Equal("unreachable", lambdaLocal.Reason);
        Assert.Equal("HttpRequestException", lambdaLocal.Detail); // the type, never the exception's own message
    }

    [Fact]
    public async Task A_reader_that_never_answers_is_cut_off_by_the_timeout()
    {
        var catalog = Catalog(
            new(new HangingReader(), null, null),
            Off(NotificationSourceStatus.ReasonNotConfigured, "x"),
            Off(NotificationSourceStatus.ReasonNotConfigured, "x"),
            TimeSpan.FromMilliseconds(150));

        var local = (await catalog.GetStatusAsync())[0];

        Assert.Equal(NotificationSourceStatus.Unreachable, local.State);
        Assert.Equal("unreachable", local.Reason);
        Assert.Equal("timeout", local.Detail);
    }

    [Fact]
    public async Task Reading_a_disabled_source_returns_its_status_instead_of_a_page()
    {
        var catalog = Catalog(
            new(new FakeReader(Empty), null, null),
            Off(NotificationSourceStatus.ReasonNotConfigured, "processor=local"),
            Off(NotificationSourceStatus.ReasonNotConfigured, "processor=local"));

        var (page, problem) = await catalog.ReadAsync("lambda", new PagedRequest(), null, null, null, null);

        Assert.Null(page);
        Assert.Equal(NotificationSourceStatus.Disabled, problem!.State);
    }

    [Fact]
    public async Task Reading_an_available_source_returns_its_page()
    {
        var catalog = Catalog(
            new(new FakeReader(() => new PagedResult<NotificationRecord>([], 7, 1, 10)), null, null),
            Off(NotificationSourceStatus.ReasonNotConfigured, "x"),
            Off(NotificationSourceStatus.ReasonNotConfigured, "x"));

        var (page, problem) = await catalog.ReadAsync("local", new PagedRequest(), null, null, null, null);

        Assert.Null(problem);
        Assert.Equal(7, page!.TotalCount);
    }

    [Theory]
    [InlineData("UnrecognizedClientException", "access-denied")]
    [InlineData("AccessDeniedException", "access-denied")]
    [InlineData("ExpiredTokenException", "access-denied")]
    public void Credential_failures_are_access_denied(string errorCode, string expected)
    {
        var (reason, detail) = SourceFailure.Classify(new Amazon.DynamoDBv2.AmazonDynamoDBException("denied") { ErrorCode = errorCode });

        Assert.Equal(expected, reason);
        Assert.Equal(errorCode, detail);
    }

    [Fact]
    public void A_missing_table_is_table_missing()
    {
        Assert.Equal("table-missing", SourceFailure.Classify(new ResourceNotFoundException("no table")).Reason);
    }

    [Fact]
    public void A_missing_credential_chain_is_access_denied()
    {
        var (reason, detail) = SourceFailure.Classify(new Amazon.Runtime.AmazonClientException("Failed to resolve AWS credentials."));

        Assert.Equal("access-denied", reason);
        Assert.Equal("NoCredentials", detail);
    }

    [Fact]
    public void A_network_failure_buried_in_an_inner_exception_is_still_unreachable()
    {
        var wrapped = new Amazon.Runtime.AmazonClientException("wrapper", new HttpRequestException("down"));

        Assert.Equal("unreachable", SourceFailure.Classify(wrapped).Reason);
    }

    [Fact]
    public void Anything_else_is_a_generic_error_named_by_its_type()
    {
        var (reason, detail) = SourceFailure.Classify(new InvalidOperationException("secret connection string here"));

        Assert.Equal("error", reason);
        Assert.Equal("InvalidOperationException", detail);
        Assert.DoesNotContain("secret", detail);
    }

    [Theory]
    [InlineData("local", "notifications-api")]
    [InlineData("lambda", "notifications-function")]
    [InlineData("lambda-local", "notifications-function")]
    public void The_origin_follows_the_source(string source, string origin)
    {
        Assert.Equal(origin, NotificationRecord.OriginOf(source));
    }
}
