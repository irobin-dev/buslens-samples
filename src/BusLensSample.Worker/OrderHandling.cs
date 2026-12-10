using System.Collections.Concurrent;
using System.Diagnostics;
using BusLensSample.Contracts;

namespace BusLensSample.Worker;

public record ProcessedOrder(Guid OrderId, string? SubmitTraceId, string? AcceptedTraceId, DateTimeOffset ProcessedAt);

public record FaultyStatus(Guid OrderId, int Attempts, bool Succeeded);

/// <summary>In-memory record of what the consumers did, exposed over HTTP for tests.</summary>
public sealed class OrderStore
{
    private readonly ConcurrentDictionary<Guid, string?> _submitTrace = new();
    private readonly ConcurrentDictionary<Guid, ProcessedOrder> _processed = new();
    private readonly ConcurrentDictionary<Guid, int> _faultyAttempts = new();
    private readonly ConcurrentDictionary<Guid, bool> _faultySucceeded = new();

    public void RecordSubmitted(Guid id, string? traceId) => _submitTrace[id] = traceId;

    public void RecordAccepted(Guid id, string? traceId) =>
        _processed[id] = new ProcessedOrder(id, _submitTrace.GetValueOrDefault(id), traceId, DateTimeOffset.UtcNow);

    public int IncrementFaultyAttempt(Guid id) => _faultyAttempts.AddOrUpdate(id, 1, (_, n) => n + 1);
    public void RecordFaultySucceeded(Guid id) => _faultySucceeded[id] = true;

    public IReadOnlyCollection<ProcessedOrder> Processed => _processed.Values.ToArray();
    public ProcessedOrder? GetProcessed(Guid id) => _processed.GetValueOrDefault(id);
    public FaultyStatus GetFaulty(Guid id) =>
        new(id, _faultyAttempts.GetValueOrDefault(id), _faultySucceeded.GetValueOrDefault(id));
}

/// <summary>Business logic shared by the SDK processors (Track 0) and the MassTransit consumers.</summary>
public sealed class OrderHandler(OrderStore store, ILogger<OrderHandler> log)
{
    private static string? TraceId => Activity.Current?.TraceId.ToString();

    public async Task<OrderAccepted> HandleSubmitAsync(SubmitOrder order, CancellationToken ct)
    {
        log.LogInformation("SubmitOrder received {OrderId} for {Customer} amount {Amount} trace {TraceId}",
            order.OrderId, order.Customer, order.Amount, TraceId);
        store.RecordSubmitted(order.OrderId, TraceId);
        await Task.Delay(200, ct);
        return new OrderAccepted(order.OrderId, DateTimeOffset.UtcNow);
    }

    public void HandleAccepted(OrderAccepted evt)
    {
        // Lets tests (and BusLens demos) produce a real MassTransit _error message on a subscription endpoint.
        if (evt.OrderId == Guid.Empty)
            throw new InvalidOperationException("Poison OrderAccepted (empty OrderId) for tests");

        log.LogInformation("OrderAccepted received {OrderId} accepted at {AcceptedAt} trace {TraceId}",
            evt.OrderId, evt.AcceptedAt, TraceId);
        store.RecordAccepted(evt.OrderId, TraceId);
    }

    public void HandleFaulty(SubmitFaultyOrder order)
    {
        var attempt = store.IncrementFaultyAttempt(order.OrderId);
        if (attempt <= order.FailTimes)
        {
            log.LogWarning("SubmitFaultyOrder {OrderId} failing attempt {Attempt} of {FailTimes}",
                order.OrderId, attempt, order.FailTimes);
            throw new InvalidOperationException($"Deliberate failure {attempt} for order {order.OrderId}");
        }
        log.LogInformation("SubmitFaultyOrder {OrderId} succeeded on attempt {Attempt}", order.OrderId, attempt);
        store.RecordFaultySucceeded(order.OrderId);
    }
}
