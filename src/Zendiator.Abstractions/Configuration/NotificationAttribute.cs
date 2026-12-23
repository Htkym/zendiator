namespace Zendiator;

public enum PublishStrategy
{
    /// <summary>Stop at the first failure and propagate it to the caller. This is the default.</summary>
    SequentialStopOnFirstError,
    /// <summary>Invoke subscribers in order and report their failures in an AggregateException.</summary>
    SequentialContinueAndAggregate,
    /// <summary>Start asynchronous subscribers before awaiting their completion. Synchronous callbacks still run inline.</summary>
    ParallelWhenAll
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false)]
public sealed class NotificationAttribute : Attribute
{
    /// <summary>Overrides the composition default unless the caller passes a strategy.</summary>
    public PublishStrategy Strategy
    {
        get; set;
    }
}

public interface ISyncNotificationHandler<TNotification> where TNotification : INotification
{
    void Handle(in TNotification notification, CancellationToken cancellationToken);
}
