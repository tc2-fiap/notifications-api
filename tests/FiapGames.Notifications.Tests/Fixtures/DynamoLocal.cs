using System.Runtime.CompilerServices;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace FiapGames.Notifications.Tests.Fixtures;

/// <summary>
/// Starts DynamoDB Local (amazon/dynamodb-local, in memory) once for the whole test run and exports DYNAMODB_ENDPOINT, which
/// DynamoNotificationReaderTests read. It has to happen when the assembly loads, before xunit discovers the tests, because
/// those tests decide at discovery time whether to skip. If DYNAMODB_ENDPOINT is already set (a Dynamo you started yourself)
/// nothing is started; if Docker is not available the variable stays unset and the live tests skip, as before.
/// </summary>
internal static class DynamoLocal
{
    private static IContainer? _container;

    public static string? Endpoint => Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT");

    // The JVM takes a while to serve after the container is "running", and Docker's port proxy accepts the TCP connection before
    // that (then resets it), so a plain connect is not proof of readiness: wait for a real HTTP answer, up to 60 s.
    private static void WaitUntilListening(string host, int port)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            try
            {
                http.GetAsync($"http://{host}:{port}/").GetAwaiter().GetResult();
                return;
            }
            catch (Exception) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(250);
            }
        }
    }

    [ModuleInitializer]
    internal static void Start()
    {
        if (Endpoint is not null)
            return;

        try
        {
            _container = new ContainerBuilder()
                .WithImage("amazon/dynamodb-local:latest")
                .WithPortBinding(8000, true)
                .WithCommand("-jar", "DynamoDBLocal.jar", "-inMemory", "-sharedDb")
                .Build();
            _container.StartAsync().GetAwaiter().GetResult();
            var port = _container.GetMappedPublicPort(8000);
            WaitUntilListening(_container.Hostname, port);
            Environment.SetEnvironmentVariable("DYNAMODB_ENDPOINT", $"http://{_container.Hostname}:{port}");
            AppDomain.CurrentDomain.ProcessExit += (_, _) => _container?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("DynamoDB Local could not be started (is Docker available?): " + ex.Message);
        }
    }
}
