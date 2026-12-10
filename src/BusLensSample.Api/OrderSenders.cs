using System.Collections.Concurrent;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using MassTransit;

namespace BusLensSample.Api;

public interface IOrderSender
{
    Task SendAsync<T>(string queue, T message, CancellationToken ct) where T : class;
    Task PublishAsync<T>(string topic, T message, CancellationToken ct) where T : class;
}

/// <summary>Track 0: plain Azure SDK, JSON body, message type in Subject.</summary>
public sealed class SdkOrderSender(ServiceBusClient client) : IOrderSender, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new();

    public Task SendAsync<T>(string queue, T message, CancellationToken ct) where T : class
    {
        var sender = _senders.GetOrAdd(queue, client.CreateSender);
        return sender.SendMessageAsync(ToMessage(message), ct);
    }

    public Task PublishAsync<T>(string topic, T message, CancellationToken ct) where T : class =>
        _senders.GetOrAdd(topic, client.CreateSender).SendMessageAsync(ToMessage(message), ct);

    private static ServiceBusMessage ToMessage<T>(T message) where T : class =>
        new(JsonSerializer.SerializeToUtf8Bytes(message))
        {
            ContentType = "application/json",
            Subject = typeof(T).Name,
        };

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _senders.Values) await s.DisposeAsync();
    }
}

/// <summary>Tracks A, B, C: MassTransit send to a named queue, publish by message type.</summary>
public sealed class MassTransitOrderSender(ISendEndpointProvider provider, IPublishEndpoint publisher) : IOrderSender
{
    public async Task SendAsync<T>(string queue, T message, CancellationToken ct) where T : class
    {
        var endpoint = await provider.GetSendEndpoint(new Uri($"queue:{queue}"));
        await endpoint.Send(message, ct);
    }

    // The topic comes from the bus's entity name for T (OrderAccepted -> "order-accepted").
    public Task PublishAsync<T>(string topic, T message, CancellationToken ct) where T : class =>
        publisher.Publish(message, ct);
}
