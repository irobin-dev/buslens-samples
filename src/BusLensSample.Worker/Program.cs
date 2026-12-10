using MassTransit;
using BusLensSample;
using BusLensSample.Contracts;
using BusLensSample.Worker;

// Azure SDK spans (Track 0) are behind an experimental switch; Aspire does not set it.
AppContext.SetSwitch("Azure.Experimental.EnableActivitySource", true);

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddOpenApi();

var track = SampleTransport.GetTrack(builder.Configuration);

builder.Services.AddSingleton<OrderStore>();
builder.Services.AddSingleton<OrderHandler>();

if (track == SampleTrack.Sdk)
{
    builder.AddAzureServiceBusClient("sb");
    builder.Services.AddHostedService<SdkProcessors>();
}
else
{
    builder.AddSampleMessaging(track);
}

var app = builder.Build();
app.MapDefaultEndpoints();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", $"BusLensSample Worker ({track})"));
}

app.MapGet("/", () => new { service = "worker", track = track.ToString() }).ExcludeFromDescription();

var results = app.MapGroup("/").WithTags("What the worker processed");
results.MapGet("/processed", (OrderStore s) => s.Processed)
    .WithSummary("Every order that went all the way through (SubmitOrder -> OrderAccepted)");
results.MapGet("/processed/{id:guid}", (Guid id, OrderStore s) =>
        s.GetProcessed(id) is { } p ? Results.Ok(p) : Results.NotFound())
    .WithSummary("One processed order, with the trace ids seen by both consumers");
results.MapGet("/faulty/{id:guid}", (Guid id, OrderStore s) => s.GetFaulty(id))
    .WithSummary("How many times a faulty order was attempted, and whether it finally succeeded");

app.Run();

static class MessagingRegistration
{
    /// <summary>Shared MassTransit registration for Tracks A, B and C.</summary>
    public static void AddSampleMessaging(this IHostApplicationBuilder builder, SampleTrack track)
    {
        var config = builder.Configuration;

        builder.Services.AddMassTransit(x =>
        {
            x.SetKebabCaseEndpointNameFormatter();
            x.AddConsumer<SubmitOrderConsumer>();
            x.AddConsumer<OrderAcceptedConsumer>();
            x.AddConsumer<FaultyOrderConsumer>();

            if (SampleTransport.UsesServiceBus(track))
            {
                x.UsingAzureServiceBus((ctx, cfg) =>
                {
                    SampleTransport.ConfigureServiceBusHost(cfg, config);
                    cfg.Message<OrderAccepted>(m => m.SetEntityName(Entities.OrderAcceptedTopic));
                    cfg.UseMessageRetry(r => r.Immediate(3));

                    cfg.ReceiveEndpoint(Entities.SubmitOrderQueue, e =>
                    {
                        e.ConfigureConsumeTopology = false; // commands: no topic + auto-forward subscription
                        e.ConfigureConsumer<SubmitOrderConsumer>(ctx);
                    });
                    cfg.ReceiveEndpoint(Entities.FaultyOrderQueue, e =>
                    {
                        e.ConfigureConsumeTopology = false;
                        e.ConfigureConsumer<FaultyOrderConsumer>(ctx);
                    });
                    // Consume straight from the subscription: avoids subscription -> queue auto-forwarding.
                    cfg.SubscriptionEndpoint<OrderAccepted>(Entities.NotificationSubscription,
                        e => e.ConfigureConsumer<OrderAcceptedConsumer>(ctx));
                });
            }
            else
            {
                x.UsingRabbitMq((ctx, cfg) =>
                {
                    SampleTransport.ConfigureRabbitHost(cfg, config);
                    cfg.Message<OrderAccepted>(m => m.SetEntityName(Entities.OrderAcceptedTopic));
                    cfg.UseMessageRetry(r => r.Immediate(3));

                    cfg.ReceiveEndpoint(Entities.SubmitOrderQueue, e =>
                    {
                        e.ConfigureConsumeTopology = false;
                        e.ConfigureConsumer<SubmitOrderConsumer>(ctx);
                    });
                    cfg.ReceiveEndpoint(Entities.FaultyOrderQueue, e =>
                    {
                        e.ConfigureConsumeTopology = false;
                        e.ConfigureConsumer<FaultyOrderConsumer>(ctx);
                    });
                    // Queue bound to the order-accepted exchange (RabbitMQ equivalent of a subscription).
                    cfg.ReceiveEndpoint(Entities.NotificationSubscription,
                        e => e.ConfigureConsumer<OrderAcceptedConsumer>(ctx));
                });
            }
        });
    }
}
