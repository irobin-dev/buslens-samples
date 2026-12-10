using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using MassTransit;
using BusLensSample;
using BusLensSample.Api;
using BusLensSample.Contracts;

// Azure SDK spans (Track 0) are behind an experimental switch; Aspire does not set it.
AppContext.SetSwitch("Azure.Experimental.EnableActivitySource", true);

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddOpenApi();

var track = SampleTransport.GetTrack(builder.Configuration);

if (track == SampleTrack.Sdk)
{
    builder.AddAzureServiceBusClient("sb");
    builder.Services.AddSingleton<IOrderSender, SdkOrderSender>();
}
else
{
    // The Api only sends and publishes; it registers no consumers.
    builder.Services.AddMassTransit(x =>
    {
        if (SampleTransport.UsesServiceBus(track))
            x.UsingAzureServiceBus((ctx, cfg) =>
            {
                SampleTransport.ConfigureServiceBusHost(cfg, builder.Configuration);
                cfg.Message<OrderAccepted>(m => m.SetEntityName(Entities.OrderAcceptedTopic));
            });
        else
            x.UsingRabbitMq((ctx, cfg) =>
            {
                SampleTransport.ConfigureRabbitHost(cfg, builder.Configuration);
                cfg.Message<OrderAccepted>(m => m.SetEntityName(Entities.OrderAcceptedTopic));
            });
    });
    builder.Services.AddScoped<IOrderSender, MassTransitOrderSender>();
}

var app = builder.Build();
app.MapDefaultEndpoints();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", $"BusLensSample Api ({track})"));
}

app.MapGet("/", () => new { service = "api", track = track.ToString() }).ExcludeFromDescription();

var orders = app.MapGroup("/orders").WithTags("Orders");

orders.MapPost("/", async (NewOrder body, IOrderSender sender, CancellationToken ct) =>
{
    var order = new SubmitOrder(Guid.NewGuid(), body.Customer, body.Amount);
    await sender.SendAsync(Entities.SubmitOrderQueue, order, ct);
    return Results.Accepted(value: new OrderAcceptedResponse(order.OrderId, Activity.Current?.TraceId.ToString()));
})
.WithSummary("Send one SubmitOrder to queue submit-order")
.Produces<OrderAcceptedResponse>(StatusCodes.Status202Accepted);

orders.MapPost("/faulty", async (int failTimes, IOrderSender sender, CancellationToken ct) =>
{
    var order = new SubmitFaultyOrder(Guid.NewGuid(), failTimes);
    await sender.SendAsync(Entities.FaultyOrderQueue, order, ct);
    return Results.Accepted(value: new OrderAcceptedResponse(order.OrderId, Activity.Current?.TraceId.ToString()));
})
.WithSummary("Send a SubmitFaultyOrder that fails failTimes times (99 = always, ends in faulty-order_error)")
.Produces<OrderAcceptedResponse>(StatusCodes.Status202Accepted);

orders.MapPost("/bulk", async (int count, IOrderSender sender, CancellationToken ct) =>
{
    var ids = new List<Guid>(count);
    for (var i = 0; i < count; i++)
    {
        var order = new SubmitOrder(Guid.NewGuid(), $"bulk-{i}", i);
        await sender.SendAsync(Entities.SubmitOrderQueue, order, ct);
        ids.Add(order.OrderId);
    }
    return Results.Accepted(value: new { OrderIds = ids });
})
.WithSummary("Send count SubmitOrder messages");

// Test helpers for checking the message viewer. Development only; never part of the real service.
if (app.Environment.IsDevelopment())
{
    var helpers = app.MapGroup("/test-helpers").WithTags("Test helpers (dev only)");

    helpers.MapPost("/publish-order-accepted", async (IOrderSender sender, CancellationToken ct, bool poison = false) =>
    {
        // poison=true publishes OrderId = Guid.Empty, which the worker always rejects (ends in an _error queue).
        var evt = new OrderAccepted(poison ? Guid.Empty : Guid.NewGuid(), DateTimeOffset.UtcNow);
        await sender.PublishAsync(Entities.OrderAcceptedTopic, evt, ct);
        return Results.Ok(new { evt.OrderId, Topic = Entities.OrderAcceptedTopic, Subscription = Entities.NotificationSubscription });
    })
    .WithSummary("Publish one OrderAccepted event to topic order-accepted (lands in subscription notification-sub). poison=true makes the worker fail it.");

    if (SampleTransport.UsesServiceBus(track) || track == SampleTrack.Sdk)
    {
        helpers.MapPost("/dead-letter-next", async (IConfiguration config, string queue = Entities.SubmitOrderQueue) =>
        {
            await using var client = new ServiceBusClient(config.GetConnectionString("sb"));
            await using var receiver = client.CreateReceiver(queue);
            var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(5));
            if (message is null)
                return Results.NotFound(new { error = $"No message waiting in '{queue}'. Stop the worker in the Aspire dashboard, send an order, then try again." });

            await receiver.DeadLetterMessageAsync(message, "ManualTest", "Dead-lettered from Swagger to test the viewer");
            return Results.Ok(new { message.MessageId, Queue = queue, DeadLetterQueue = $"{queue}/$DeadLetterQueue" });
        })
        .WithSummary("Move the next waiting message in a queue to its native dead-letter queue (stop the worker first)");
    }
}

app.Run();

public record NewOrder(string Customer, decimal Amount);
public record OrderAcceptedResponse(Guid OrderId, string? TraceId);
