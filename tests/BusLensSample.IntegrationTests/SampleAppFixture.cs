using Aspire.Hosting;

namespace BusLensSample.IntegrationTests;

/// <summary>
/// Starts the whole AppHost once per test class, on a fresh (session-lifetime) emulator or RabbitMQ.
/// Track comes from SAMPLE_TRACK (Sdk | MassTransitV9 | MassTransitV8 | RabbitMq), default MassTransitV8 (as the AppHost).
/// </summary>
public sealed class SampleAppFixture : IAsyncLifetime
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(6);

    public string Track { get; } = Environment.GetEnvironmentVariable("SAMPLE_TRACK") ?? "MassTransitV8";
    public DistributedApplication App { get; private set; } = null!;
    public HttpClient Api { get; private set; } = null!;
    public HttpClient Worker { get; private set; } = null!;

    public bool IsRabbit => Track.Equals("RabbitMq", StringComparison.OrdinalIgnoreCase);
    public bool IsSdk => Track.Equals("Sdk", StringComparison.OrdinalIgnoreCase);

    public async ValueTask InitializeAsync()
    {
        using var cts = new CancellationTokenSource(StartTimeout);

        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.BusLensSample_AppHost>(
            [$"Messaging:Track={Track}", "Messaging:EmulatorLifetime=Session", "BusLens:Port=0"], cts.Token);

        App = await builder.BuildAsync(cts.Token);
        await App.StartAsync(cts.Token);

        // /health includes the MassTransit bus health check, so "healthy" means the bus connected (T1).
        await App.ResourceNotifications.WaitForResourceHealthyAsync("api", cts.Token);
        await App.ResourceNotifications.WaitForResourceHealthyAsync("worker", cts.Token);

        Api = App.CreateHttpClient("api");
        Worker = App.CreateHttpClient("worker");
    }

    public async ValueTask DisposeAsync()
    {
        Api?.Dispose();
        Worker?.Dispose();
        if (App is not null) await App.DisposeAsync();
    }
}
