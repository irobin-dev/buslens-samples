namespace BusLensSample.IntegrationTests;

/// <summary>Scenarios T2-T7 from docs/FINDINGS.md (T1 = fixture start-up, T9 = this suite passing).</summary>
public sealed class MessageFlowTests(SampleAppFixture fx, ITestOutputHelper output) : IClassFixture<SampleAppFixture>
{
    private static readonly TimeSpan FlowTimeout = TimeSpan.FromSeconds(30);

    private record Accepted(Guid OrderId, string? TraceId);
    private record Bulk(List<Guid> OrderIds);
    private record Processed(Guid OrderId, string? SubmitTraceId, string? AcceptedTraceId);
    private record Faulty(Guid OrderId, int Attempts, bool Succeeded);

    // T2 + T3
    [Fact]
    public async Task SubmitOrder_FlowsThroughToNotification()
    {
        var accepted = await PostOrderAsync();
        var processed = await WaitForProcessedAsync(accepted.OrderId, FlowTimeout);

        Assert.NotNull(processed);
        var all = await fx.Worker.GetFromJsonAsync<List<Processed>>("/processed", TestContext.Current.CancellationToken);
        Assert.Contains(all!, p => p.OrderId == accepted.OrderId);
    }

    // T6: one trace from the Api request through the queue, the worker, the topic and the worker again.
    [Fact]
    public async Task SubmitOrder_IsOneTraceEndToEnd()
    {
        var accepted = await PostOrderAsync();
        var processed = await WaitForProcessedAsync(accepted.OrderId, FlowTimeout);

        output.WriteLine($"api trace {accepted.TraceId}, submit consumer {processed?.SubmitTraceId}, notification consumer {processed?.AcceptedTraceId}");
        Assert.NotNull(processed);
        Assert.False(string.IsNullOrEmpty(accepted.TraceId));
        Assert.Equal(accepted.TraceId, processed!.SubmitTraceId);
        Assert.Equal(accepted.TraceId, processed.AcceptedTraceId);
    }

    // T4: fails twice, succeeds on the third call, nothing dead-lettered.
    [Fact]
    public async Task FaultyOrder_RetriesThenSucceeds()
    {
        var accepted = await PostAsync("/orders/faulty?failTimes=2");

        var status = await PollAsync(() => fx.Worker.GetFromJsonAsync<Faulty>($"/faulty/{accepted.OrderId}"),
            s => s is { Succeeded: true }, FlowTimeout);

        Assert.True(status?.Succeeded, $"Not succeeded; attempts = {status?.Attempts}");
        Assert.Equal(3, status!.Attempts);
        Assert.Null(await new BrokerProbe(fx).FindFailedAsync(accepted.OrderId, TimeSpan.FromSeconds(3)));
    }

    // T5: always fails, ends up dead-lettered (location recorded in the test output).
    [Fact]
    public async Task FaultyOrder_AlwaysFails_IsDeadLettered()
    {
        var accepted = await PostAsync("/orders/faulty?failTimes=99");

        var location = await new BrokerProbe(fx).FindFailedAsync(accepted.OrderId, TimeSpan.FromSeconds(60));
        var status = await fx.Worker.GetFromJsonAsync<Faulty>($"/faulty/{accepted.OrderId}");

        output.WriteLine($"Track {fx.Track}: dead-lettered to {location ?? "<not found>"} after {status?.Attempts} attempts");
        if (location is null) output.WriteLine(await new BrokerProbe(fx).DescribeServiceBusAsync());
        // Track 0 relies on the broker (MaxDeliveryCount 3 -> native DLQ); MassTransit moves it to its _error queue
        // after 1 + 3 immediate retries. Anything else means a fallback path kicked in.
        Assert.Equal(fx.IsSdk ? "faulty-order/$DeadLetterQueue" : "faulty-order_error", location);
        Assert.Equal(fx.IsSdk ? 3 : 4, status!.Attempts);
        Assert.False(status.Succeeded);
    }

    // T7: 50 orders without hitting the emulator's connection cap.
    [Fact]
    public async Task Bulk_FiftyOrders_AllProcessed()
    {
        var resp = await fx.Api.PostAsync("/orders/bulk?count=50", null, TestContext.Current.CancellationToken);
        resp.EnsureSuccessStatusCode();
        var bulk = (await resp.Content.ReadFromJsonAsync<Bulk>(TestContext.Current.CancellationToken))!;

        var done = await PollAsync(async () =>
            {
                var all = await fx.Worker.GetFromJsonAsync<List<Processed>>("/processed");
                return bulk.OrderIds.Count(id => all!.Any(p => p.OrderId == id));
            },
            n => n == 50, TimeSpan.FromSeconds(90));

        Assert.Equal(50, done);
    }

    private Task<Accepted> PostOrderAsync() => PostAsync("/orders", new { customer = "Robin", amount = 499.00m });

    private async Task<Accepted> PostAsync(string path, object? body = null)
    {
        var resp = body is null
            ? await fx.Api.PostAsync(path, null, TestContext.Current.CancellationToken)
            : await fx.Api.PostAsJsonAsync(path, body, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<Accepted>(TestContext.Current.CancellationToken))!;
    }

    private Task<Processed?> WaitForProcessedAsync(Guid id, TimeSpan timeout) =>
        PollAsync(async () =>
        {
            var r = await fx.Worker.GetAsync($"/processed/{id}");
            return r.IsSuccessStatusCode ? await r.Content.ReadFromJsonAsync<Processed>() : null;
        }, p => p is not null, timeout);

    private static async Task<T> PollAsync<T>(Func<Task<T>> get, Func<T, bool> done, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        T value = await get();
        while (!done(value) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
            value = await get();
        }
        return value;
    }
}
