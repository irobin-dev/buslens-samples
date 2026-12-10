using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;

namespace BusLensSample.IntegrationTests;

/// <summary>Finds where a failed message ended up: native dead-letter queue or MassTransit's _error queue.</summary>
public sealed class BrokerProbe(SampleAppFixture fx)
{
    /// <summary>Returns the location ("faulty-order/$DeadLetterQueue", "faulty-order_error", ...) holding the order, or null.</summary>
    public async Task<string?> FindFailedAsync(Guid orderId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var where = fx.IsRabbit ? await FindInRabbitAsync(orderId) : await FindInServiceBusAsync(orderId);
            if (where is not null) return where;
            await Task.Delay(1000);
        }
        return null;
    }

    /// <summary>Every queue with its active and dead-letter counts, via the admin client on port 5300.</summary>
    public async Task<string> DescribeServiceBusAsync()
    {
        if (fx.IsRabbit) return "(rabbit)";
        var admin = new Azure.Messaging.ServiceBus.Administration.ServiceBusAdministrationClient(
            await fx.App.GetConnectionStringAsync("sb-admin"));
        var lines = new List<string>();
        await foreach (var q in admin.GetQueuesRuntimePropertiesAsync())
            lines.Add($"queue {q.Name}: active={q.ActiveMessageCount} dlq={q.DeadLetterMessageCount}");
        await foreach (var t in admin.GetTopicsAsync())
        {
            lines.Add($"topic {t.Name}");
            await foreach (var s in admin.GetSubscriptionsRuntimePropertiesAsync(t.Name))
                lines.Add($"  sub {s.SubscriptionName}: active={s.ActiveMessageCount} dlq={s.DeadLetterMessageCount}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private async Task<string?> FindInServiceBusAsync(Guid orderId)
    {
        var cs = await fx.App.GetConnectionStringAsync("sb");
        await using var client = new ServiceBusClient(cs);
        var id = orderId.ToString();

        var locations = new (string Name, Func<ServiceBusReceiver> Create)[]
        {
            ("faulty-order/$DeadLetterQueue", () => client.CreateReceiver("faulty-order",
                new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter })),
            ("faulty-order_error", () => client.CreateReceiver("faulty-order_error")),
            ("faulty-order_error/$DeadLetterQueue", () => client.CreateReceiver("faulty-order_error",
                new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter })),
        };

        foreach (var (name, create) in locations)
        {
            try
            {
                await using var receiver = create();
                var msgs = await receiver.PeekMessagesAsync(100);
                if (msgs.Any(m => m.Body.ToString().Contains(id, StringComparison.OrdinalIgnoreCase)))
                    return name;
            }
            catch (ServiceBusException e) when (e.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
            {
                // e.g. Track 0 has no _error queue
            }
        }
        return null;
    }

    private async Task<string?> FindInRabbitAsync(Guid orderId)
    {
        var amqp = new Uri((await fx.App.GetConnectionStringAsync("rabbit"))!);
        var mgmt = fx.App.GetEndpoint("rabbit", "management");
        using var http = new HttpClient { BaseAddress = mgmt };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(amqp.UserInfo))));

        var body = JsonContent.Create(new { count = 100, ackmode = "ack_requeue_true", encoding = "auto" });
        var resp = await http.PostAsync("/api/queues/%2F/faulty-order_error/get", body);
        if (!resp.IsSuccessStatusCode) return null;
        var text = await resp.Content.ReadAsStringAsync();
        return text.Contains(orderId.ToString(), StringComparison.OrdinalIgnoreCase) ? "faulty-order_error" : null;
    }
}
