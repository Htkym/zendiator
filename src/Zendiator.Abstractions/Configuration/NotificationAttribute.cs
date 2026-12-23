namespace Zendiator;

public enum PublishStrategy
{
    SequentialStopOnFirstError,
    SequentialContinueAndAggregate,
    ParallelWhenAll
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false)]
public sealed class NotificationAttribute : Attribute
{
    public PublishStrategy Strategy
    {
        get; set;
    }
}

public interface ISyncNotificationHandler<TNotification> where TNotification : INotification
{
    void Handle(in TNotification notification, CancellationToken cancellationToken);
}
