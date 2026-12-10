using System.Text.Json;
using Azure.Messaging.ServiceBus;
using BusLensSample.Contracts;

namespace BusLensSample.Worker;

/// <summary>
/// Track 0: plain Azure SDK. One ServiceBusProcessor per entity. A thrown exception abandons the
/// message; after the entity's MaxDeliveryCount the broker moves it to the native dead-letter queue.
/// </summary>
public sealed class SdkProcessors(ServiceBusClient client, OrderHandler handler, ILogger<SdkProcessors> log)
    : IHostedService, IAsyncDisposable
{
    private readonly List<ServiceBusProcessor> _processors = [];
    private ServiceBusSender? _topicSender;

    public async Task StartAsync(CancellationToken ct)
    {
        _topicSender = client.CreateSender(Entities.OrderAcceptedTopic);
        var options = new ServiceBusProcessorOptions { MaxConcurrentCalls = 4 };

        var submit = client.CreateProcessor(Entities.SubmitOrderQueue, options);
        submit.ProcessMessageAsync += async args =>
        {
            var order = Deserialize<SubmitOrder>(args.Message);
            var accepted = await handler.HandleSubmitAsync(order, args.CancellationToken);
            await _topicSender.SendMessageAsync(new ServiceBusMessage(JsonSerializer.SerializeToUtf8Bytes(accepted))
            {
                ContentType = "application/json",
                Subject = nameof(OrderAccepted),
            }, args.CancellationToken);
        };

        var notification = client.CreateProcessor(Entities.OrderAcceptedTopic, Entities.NotificationSubscription, options);
        notification.ProcessMessageAsync += args =>
        {
            handler.HandleAccepted(Deserialize<OrderAccepted>(args.Message));
            return Task.CompletedTask;
        };

        var faulty = client.CreateProcessor(Entities.FaultyOrderQueue, options);
        faulty.ProcessMessageAsync += args =>
        {
            handler.HandleFaulty(Deserialize<SubmitFaultyOrder>(args.Message));
            return Task.CompletedTask;
        };

        foreach (var p in new[] { submit, notification, faulty })
        {
            p.ProcessErrorAsync += args =>
            {
                log.LogWarning(args.Exception, "Processor error on {Entity} ({Source})", args.EntityPath, args.ErrorSource);
                return Task.CompletedTask;
            };
            _processors.Add(p);
            await p.StartProcessingAsync(ct);
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        foreach (var p in _processors) await p.StopProcessingAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var p in _processors) await p.DisposeAsync();
        if (_topicSender is not null) await _topicSender.DisposeAsync();
    }

    private static T Deserialize<T>(ServiceBusReceivedMessage m) =>
        m.Body.ToObjectFromJson<T>(JsonSerializerOptions.Web)
        ?? throw new InvalidOperationException($"Empty {typeof(T).Name} body");
}
