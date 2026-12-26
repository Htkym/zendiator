namespace Zendiator.PubSub;

internal sealed class PubSubScopeTracker : IDisposable
{
    private readonly object _gate = new();
    private HashSet<PubSubSubscription>? _subscriptions = [];

    internal bool TryTrack(PubSubSubscription subscription)
    {
        lock (_gate)
            return _subscriptions?.Add(subscription) == true;
    }

    internal void Untrack(PubSubSubscription subscription)
    {
        lock (_gate)
            _subscriptions?.Remove(subscription);
    }

    public void Dispose()
    {
        HashSet<PubSubSubscription>? subscriptions;
        lock (_gate)
        {
            subscriptions = _subscriptions;
            _subscriptions = null;
        }

        if (subscriptions is not null)
            foreach (var subscription in subscriptions)
                subscription.Dispose();
    }
}
