using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using FiapGames.Contracts;
using FiapGames.Notifications.Api.Consumers;
using FiapGames.Notifications.Tests.Fixtures;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace FiapGames.Notifications.Tests;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public class NotificationsApiIntegrationTests(PostgresFixture postgres)
{
    private static string? DynamoEndpoint => Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT");

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private async Task<string> CreateNotificationsTable(Guid orderId, Guid userId)
    {
        Skip.If(DynamoEndpoint is null, "DynamoDB Local is not available.");
        var table = $"notifications-{Guid.NewGuid():N}";
        using var client = new AmazonDynamoDBClient(new BasicAWSCredentials("test", "test"),
            new AmazonDynamoDBConfig { ServiceURL = DynamoEndpoint, AuthenticationRegion = "us-east-1" });

        await client.CreateTableAsync(new CreateTableRequest
        {
            TableName = table,
            BillingMode = BillingMode.PAY_PER_REQUEST,
            AttributeDefinitions =
            [
                new("DedupeKey", ScalarAttributeType.S), new("ListKey", ScalarAttributeType.S),
                new("CreatedAtUtc", ScalarAttributeType.S), new("OrderId", ScalarAttributeType.S)
            ],
            KeySchema = [new("DedupeKey", KeyType.HASH)],
            GlobalSecondaryIndexes =
            [
                new GlobalSecondaryIndex { IndexName = "by-created", Projection = new Projection { ProjectionType = ProjectionType.ALL },
                    KeySchema = [new("ListKey", KeyType.HASH), new("CreatedAtUtc", KeyType.RANGE)] },
                new GlobalSecondaryIndex { IndexName = "by-order", Projection = new Projection { ProjectionType = ProjectionType.ALL },
                    KeySchema = [new("OrderId", KeyType.HASH), new("CreatedAtUtc", KeyType.RANGE)] }
            ]
        });

        await client.PutItemAsync(table, new Dictionary<string, AttributeValue>
        {
            ["DedupeKey"] = new($"payment-processed:{orderId}"), ["Id"] = new(Guid.NewGuid().ToString()), ["Type"] = new("PurchaseConfirmation"),
            ["UserId"] = new(userId.ToString()), ["Recipient"] = new("ana@example.com"), ["Subject"] = new("Your purchase is confirmed!"),
            ["Body"] = new("b"), ["Channel"] = new("Console"), ["Status"] = new("Sent"),
            ["CreatedAtUtc"] = new(DateTime.UtcNow.ToString("o")), ["ListKey"] = new("ALL"), ["OrderId"] = new(orderId.ToString())
        });
        return table;
    }

    // --- local mode: Postgres + consumers ---------------------------------------------------------------------------

    private NotificationsApiFactory Local()
    {
        postgres.SkipIfUnavailable();
        return new NotificationsApiFactory("local", postgres);
    }

    [SkippableFact]
    public async Task Health_and_version_are_public_and_the_notification_routes_are_admin_only()
    {
        using var factory = Local();
        var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/version")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/notifications/admin")).StatusCode);

        var player = factory.ClientFor("Player");
        foreach (var path in new[] { "/api/notifications/admin", $"/api/notifications?orderId={Guid.NewGuid()}", "/api/notifications/version" })
            Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync(path)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await factory.ClientFor("Admin").GetAsync("/api/notifications/version")).StatusCode);
    }

    [SkippableFact]
    public async Task A_user_created_event_sends_a_welcome_notification_once_even_if_redelivered()
    {
        using var factory = Local();
        var harness = factory.Services.GetRequiredService<ITestHarness>();
        await harness.Start();
        var user = Guid.NewGuid();

        await harness.Bus.Publish(new UserCreatedEvent(user, "Ana", "ana@example.com"));
        await harness.Bus.Publish(new UserCreatedEvent(user, "Ana", "ana@example.com"));
        var consumer = harness.GetConsumerHarness<UserCreatedConsumer>();
        await WaitFor(() => consumer.Consumed.Select<UserCreatedEvent>().Count() == 2);

        var admin = factory.ClientFor("Admin");
        var page = await Json(await admin.GetAsync("/api/notifications/admin?type=Welcome&pageSize=100"));
        var mine = page.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("userId").GetGuid() == user).ToList();
        var welcome = Assert.Single(mine);
        Assert.Equal("Sent", welcome.GetProperty("status").GetString());
        Assert.Equal("ana@example.com", welcome.GetProperty("recipient").GetString());
    }

    [SkippableFact]
    public async Task A_payment_event_notifies_the_user_and_a_rejected_one_is_a_payment_failed_notification()
    {
        using var factory = Local();
        var harness = factory.Services.GetRequiredService<ITestHarness>();
        await harness.Start();
        var user = Guid.NewGuid(); var approved = Guid.NewGuid(); var rejected = Guid.NewGuid(); var stranger = Guid.NewGuid();

        await harness.Bus.Publish(new UserCreatedEvent(user, "Ana", "ana@example.com"));
        var users = harness.GetConsumerHarness<UserCreatedConsumer>();
        await WaitFor(() => users.Consumed.Select<UserCreatedEvent>().Any());

        await harness.Bus.Publish(new PaymentProcessedEvent(approved, user, PaymentStatus.Approved));
        await harness.Bus.Publish(new PaymentProcessedEvent(rejected, user, PaymentStatus.Rejected));
        await harness.Bus.Publish(new PaymentProcessedEvent(Guid.NewGuid(), stranger, PaymentStatus.Approved)); // no projection: logged, not sent
        var payments = harness.GetConsumerHarness<PaymentProcessedConsumer>();
        await WaitFor(() => payments.Consumed.Select<PaymentProcessedEvent>().Count() == 3);

        var admin = factory.ClientFor("Admin");
        var confirmation = await Json(await admin.GetAsync($"/api/notifications?orderId={approved}"));
        Assert.Equal("PurchaseConfirmation", Assert.Single(confirmation.EnumerateArray()).GetProperty("type").GetString());
        var failed = await Json(await admin.GetAsync($"/api/notifications?orderId={rejected}"));
        Assert.Equal("PaymentFailed", Assert.Single(failed.EnumerateArray()).GetProperty("type").GetString());
    }

    [SkippableFact]
    public async Task The_session_cookie_authenticates_reads_and_the_token_revocation_event_ends_it()
    {
        using var factory = Local();
        var token = factory.Token(Guid.NewGuid(), "Admin");
        var cookie = $"fiap_session={token}";
        var client = factory.CreateClient();

        HttpRequestMessage Request(HttpMethod method, bool csrf)
        {
            var r = new HttpRequestMessage(method, "/api/notifications/admin");
            r.Headers.Add("Cookie", cookie);
            if (csrf) r.Headers.Add("X-Requested-With", "fiap-web");
            return r;
        }

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Get, false))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(HttpMethod.Post, false))).StatusCode); // CSRF guard answers before routing
        Assert.NotEqual(HttpStatusCode.Forbidden, (await client.SendAsync(Request(HttpMethod.Post, true))).StatusCode);

        var jti = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token).Id;
        var harness = factory.Services.GetRequiredService<ITestHarness>();
        await harness.Start();
        await harness.Bus.Publish(new TokenRevokedEvent(jti, DateTime.UtcNow.AddMinutes(10)));
        var revoked = harness.GetConsumerHarness<TokenRevokedConsumer>();
        await WaitFor(() => revoked.Consumed.Select<TokenRevokedEvent>().Any());
        await Task.Delay(200);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request(HttpMethod.Get, false))).StatusCode);
    }

    // --- lambda and both modes: DynamoDB Local ------------------------------------------------------------------------

    [SkippableFact]
    public async Task In_lambda_mode_the_admin_reads_what_the_lambda_stored_in_dynamodb()
    {
        var order = Guid.NewGuid(); var user = Guid.NewGuid();
        var table = await CreateNotificationsTable(order, user);
        using var factory = new NotificationsApiFactory("lambda", dynamoEndpoint: DynamoEndpoint, dynamoTable: table);
        var admin = factory.ClientFor("Admin");

        var byOrder = await Json(await admin.GetAsync($"/api/notifications?orderId={order}"));
        var only = Assert.Single(byOrder.EnumerateArray());
        Assert.Equal("Your purchase is confirmed!", only.GetProperty("subject").GetString());

        var all = await Json(await admin.GetAsync("/api/notifications/admin?type=PurchaseConfirmation"));
        Assert.Equal(1, all.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().GetAsync("/health")).StatusCode);
    }

    [SkippableFact]
    public async Task In_both_mode_the_two_stores_are_merged()
    {
        postgres.SkipIfUnavailable();
        var order = Guid.NewGuid(); var user = Guid.NewGuid();
        var table = await CreateNotificationsTable(order, user);
        using var factory = new NotificationsApiFactory("both", postgres, DynamoEndpoint, table);
        var harness = factory.Services.GetRequiredService<ITestHarness>();
        await harness.Start();

        await harness.Bus.Publish(new UserCreatedEvent(user, "Ana", "ana@example.com"));
        var users = harness.GetConsumerHarness<UserCreatedConsumer>();
        await WaitFor(() => users.Consumed.Select<UserCreatedEvent>().Any()); // the projection must exist before the payment arrives
        await harness.Bus.Publish(new PaymentProcessedEvent(order, user, PaymentStatus.Approved));
        var payments = harness.GetConsumerHarness<PaymentProcessedConsumer>();
        await WaitFor(() => payments.Consumed.Select<PaymentProcessedEvent>().Any());

        var byOrder = await Json(await factory.ClientFor("Admin").GetAsync($"/api/notifications?orderId={order}"));
        Assert.Equal(2, byOrder.GetArrayLength()); // one from Postgres (local), one from DynamoDB (lambda)
    }

    // --- the sources: which work, and why not ---------------------------------------------------------------------------

    private static JsonElement Source(JsonElement sources, string name) =>
        sources.EnumerateArray().Single(s => s.GetProperty("source").GetString() == name);

    [SkippableFact]
    public async Task In_local_mode_the_local_source_works_and_receives_notifications_and_the_others_say_what_to_configure()
    {
        postgres.SkipIfUnavailable();
        using var factory = new NotificationsApiFactory("local", postgres);
        var admin = factory.ClientFor("Admin");

        var sources = await Json(await admin.GetAsync("/api/notifications/admin/sources"));

        Assert.Equal("available", Source(sources, "local").GetProperty("state").GetString());
        Assert.True(Source(sources, "local").GetProperty("processing").GetBoolean());
        Assert.Equal("not-configured", Source(sources, "lambda-local").GetProperty("reason").GetString());
        Assert.Equal("DynamoLocal:ServiceUrl", Source(sources, "lambda-local").GetProperty("detail").GetString());
        Assert.Equal("not-configured", Source(sources, "lambda").GetProperty("reason").GetString());
        Assert.Equal("Dynamo:NotificationsTable", Source(sources, "lambda").GetProperty("detail").GetString());
    }

    [SkippableFact]
    public async Task In_lambda_mode_the_postgres_history_is_still_readable_but_no_longer_fed()
    {
        postgres.SkipIfUnavailable();
        var order = Guid.NewGuid(); var user = Guid.NewGuid();
        var table = await CreateNotificationsTable(order, user);
        using var factory = new NotificationsApiFactory("lambda", postgres, DynamoEndpoint, table);
        var admin = factory.ClientFor("Admin");

        var sources = await Json(await admin.GetAsync("/api/notifications/admin/sources"));

        Assert.Equal("available", Source(sources, "local").GetProperty("state").GetString());
        Assert.False(Source(sources, "local").GetProperty("processing").GetBoolean());
        Assert.Equal("available", Source(sources, "lambda-local").GetProperty("state").GetString());
        Assert.True(Source(sources, "lambda-local").GetProperty("processing").GetBoolean());
        Assert.Equal("notifications-function", Source(sources, "lambda-local").GetProperty("origin").GetString());
        Assert.Equal("not-configured", Source(sources, "lambda").GetProperty("reason").GetString());
    }

    [SkippableFact]
    public async Task Asking_for_one_source_returns_only_its_rows_with_the_function_as_origin()
    {
        var order = Guid.NewGuid(); var user = Guid.NewGuid();
        var table = await CreateNotificationsTable(order, user);
        using var factory = new NotificationsApiFactory("lambda", dynamoEndpoint: DynamoEndpoint, dynamoTable: table);
        var admin = factory.ClientFor("Admin");

        var rows = await Json(await admin.GetAsync("/api/notifications/admin?source=lambda-local"));

        Assert.Equal(1, rows.GetProperty("totalCount").GetInt32());
        var item = rows.GetProperty("items")[0];
        Assert.Equal("notifications-function", item.GetProperty("origin").GetString());
    }

    [SkippableFact]
    public async Task Asking_for_a_source_that_is_not_configured_is_a_409_with_the_reason()
    {
        var order = Guid.NewGuid(); var user = Guid.NewGuid();
        var table = await CreateNotificationsTable(order, user);
        using var factory = new NotificationsApiFactory("lambda", dynamoEndpoint: DynamoEndpoint, dynamoTable: table);
        var admin = factory.ClientFor("Admin");

        var notRead = await admin.GetAsync("/api/notifications/admin?source=lambda");
        var body = JsonDocument.Parse(await notRead.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.Conflict, notRead.StatusCode);
        Assert.Equal("not-configured", body.GetProperty("reason").GetString());
        Assert.Equal("Dynamo:NotificationsTable", body.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/notifications/admin?source=sideways")).StatusCode);
    }

    [SkippableFact]
    public async Task A_table_that_does_not_exist_is_reported_as_table_missing_and_503()
    {
        Skip.If(DynamoEndpoint is null, "DynamoDB Local is not available.");
        using var factory = new NotificationsApiFactory("lambda", dynamoEndpoint: DynamoEndpoint, dynamoTable: $"absent-{Guid.NewGuid():N}");
        var admin = factory.ClientFor("Admin");

        var sources = await Json(await admin.GetAsync("/api/notifications/admin/sources"));
        var read = await admin.GetAsync("/api/notifications/admin?source=lambda-local");

        Assert.Equal("unreachable", Source(sources, "lambda-local").GetProperty("state").GetString());
        Assert.Equal("table-missing", Source(sources, "lambda-local").GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, read.StatusCode);
    }

    [SkippableFact]
    public async Task A_dynamodb_that_refuses_connections_is_reported_as_unreachable()
    {
        using var factory = new NotificationsApiFactory("lambda", dynamoEndpoint: "http://127.0.0.1:1", dynamoTable: "any");
        var admin = factory.ClientFor("Admin");

        var sources = await Json(await admin.GetAsync("/api/notifications/admin/sources"));

        Assert.Equal("unreachable", Source(sources, "lambda-local").GetProperty("state").GetString());
        Assert.Equal("unreachable", Source(sources, "lambda-local").GetProperty("reason").GetString());
    }

    [SkippableFact]
    public async Task A_player_cannot_read_the_sources()
    {
        postgres.SkipIfUnavailable();
        using var factory = new NotificationsApiFactory("local", postgres);

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor("Player").GetAsync("/api/notifications/admin/sources")).StatusCode);
    }

    [SkippableFact]
    public void An_unknown_processor_or_local_processing_without_postgres_stops_the_service_at_startup()
    {
        postgres.SkipIfUnavailable();

        Assert.ThrowsAny<Exception>(() => new NotificationsApiFactory("sideways", postgres).CreateClient());
        Assert.ThrowsAny<Exception>(() => new NotificationsApiFactory("local").CreateClient()); // local processing needs PostgreSQL
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(100);
        Assert.True(condition(), "timed out waiting for the message to be consumed");
    }

    [SkippableFact]
    public async Task Metrics_are_exposed_without_authentication_and_carry_no_recipient_data()
    {
        using var factory = Local();
        var harness = factory.Services.GetRequiredService<ITestHarness>();
        await harness.Start();
        await harness.Bus.Publish(new UserCreatedEvent(Guid.NewGuid(), "Ana", "metrics-ana@example.com"));
        await WaitFor(() => harness.GetConsumerHarness<UserCreatedConsumer>().Consumed.Select<UserCreatedEvent>().Any());

        var response = await factory.CreateClient().GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var metrics = await response.Content.ReadAsStringAsync();
        Assert.Contains("fiapgames_notifications_total{type=\"welcome\",status=\"sent\"}", metrics);
        Assert.DoesNotContain("metrics-ana@example.com", metrics);
    }
}
