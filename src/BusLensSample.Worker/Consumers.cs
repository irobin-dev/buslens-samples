using MassTransit;
using BusLensSample.Contracts;

namespace BusLensSample.Worker;

public sealed class SubmitOrderConsumer(OrderHandler handler) : IConsumer<SubmitOrder>
{
    public async Task Consume(ConsumeContext<SubmitOrder> context)
    {
        var accepted = await handler.HandleSubmitAsync(context.Message, context.CancellationToken);
        await context.Publish(accepted, context.CancellationToken);
    }
}

public sealed class OrderAcceptedConsumer(OrderHandler handler) : IConsumer<OrderAccepted>
{
    public Task Consume(ConsumeContext<OrderAccepted> context)
    {
        handler.HandleAccepted(context.Message);
        return Task.CompletedTask;
    }
}

public sealed class FaultyOrderConsumer(OrderHandler handler) : IConsumer<SubmitFaultyOrder>
{
    public Task Consume(ConsumeContext<SubmitFaultyOrder> context)
    {
        handler.HandleFaulty(context.Message);
        return Task.CompletedTask;
    }
}
