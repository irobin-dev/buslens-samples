namespace BusLensSample.Contracts;

/// <summary>Command, sent to queue <c>submit-order</c>.</summary>
public record SubmitOrder(Guid OrderId, string Customer, decimal Amount);

/// <summary>Event, published to topic <c>order-accepted</c>.</summary>
public record OrderAccepted(Guid OrderId, DateTimeOffset AcceptedAt);

/// <summary>Command, sent to queue <c>faulty-order</c>. Fails <see cref="FailTimes"/> times per order (99 = always).</summary>
public record SubmitFaultyOrder(Guid OrderId, int FailTimes);

/// <summary>Entity names shared by the AppHost declarations and every transport track.</summary>
public static class Entities
{
    public const string SubmitOrderQueue = "submit-order";
    public const string FaultyOrderQueue = "faulty-order";
    public const string OrderAcceptedTopic = "order-accepted";
    public const string NotificationSubscription = "notification-sub";
    /// <summary>Subscription with no consumer: keeps a copy of every <see cref="OrderAccepted"/> to browse in BusLens.</summary>
    public const string AuditSubscription = "audit-sub";
}
