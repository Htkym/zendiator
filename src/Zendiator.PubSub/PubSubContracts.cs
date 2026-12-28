using System.Diagnostics.CodeAnalysis;

namespace Zendiator.PubSub;

public delegate bool PubSubFilter<TMessage>(in TMessage message);
public delegate void SyncPubSubHandler<TMessage>(in TMessage message);

internal abstract class SubscriptionNode
{
    internal long Version;
    internal int Alive;

    internal abstract void Remove(long version);
}

public readonly struct PubSubSubscription : IDisposable, IEquatable<PubSubSubscription>
{
    internal readonly SubscriptionNode? Node;
    internal readonly long Version;

    internal PubSubSubscription(SubscriptionNode node)
    {
        Node = node;
        Version = node.Version;
    }

    public bool IsActive => Node is not null && Volatile.Read(ref Node.Alive) != 0 && Volatile.Read(ref Node.Version) == Version;
    public void Dispose() => Node?.Remove(Version);
    public bool Equals(PubSubSubscription other) => Node == other.Node && Version == other.Version;
    public override bool Equals(object? obj) => obj is PubSubSubscription other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Node, Version);
    public static bool operator ==(PubSubSubscription left, PubSubSubscription right) => left.Equals(right);
    public static bool operator !=(PubSubSubscription left, PubSubSubscription right) => !left.Equals(right);
}

public enum PubSubOverflowPolicy
{
    Wait = 0,
    DropOldest = 1,
    DropWrite = 2,
    FailSubscriber = 3
}

public sealed class PubSubOverflowException() : InvalidOperationException("The subscriber stream buffer overflowed.");

public readonly record struct PubSubStreamOptions(
    int Capacity = 64,
    PubSubOverflowPolicy Overflow = PubSubOverflowPolicy.Wait,
    bool ReplayLatest = false);

public interface IPublisher<TMessage>
{
    /// <summary>Publish using the topic's strategy without a cancellation token.</summary>
    PublishOperation PublishAsync(TMessage message) => new(PublishAsync(message, default, null));
    ValueTask PublishAsync(TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null);
}

public interface ISubscriber<TMessage>
{
    int SubscriberCount
    {
        get;
    }
    bool TryGetLatest([MaybeNullWhen(false)] out TMessage message);
    PubSubSubscription Subscribe(Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
    PubSubSubscription SubscribeAsync(Func<TMessage, CancellationToken, ValueTask> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
    IAsyncEnumerable<TMessage> StreamAsync(PubSubStreamOptions options = default, PubSubFilter<TMessage>? filter = null, CancellationToken cancellationToken = default);
}

public interface IPublisher<TKey, TMessage> where TKey : notnull
{
    ValueTask PublishAsync(TKey key, TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null);
}

public interface ISubscriber<TKey, TMessage> where TKey : notnull
{
    int TotalSubscriberCount
    {
        get;
    }
    int GetSubscriberCount(TKey key);
    bool TryGetLatest(TKey key, [MaybeNullWhen(false)] out TMessage message);
    PubSubSubscription Subscribe(TKey key, Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
    PubSubSubscription SubscribeAsync(TKey key, Func<TMessage, CancellationToken, ValueTask> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
    IAsyncEnumerable<TMessage> StreamAsync(TKey key, PubSubStreamOptions options = default, PubSubFilter<TMessage>? filter = null, CancellationToken cancellationToken = default);
}

public interface ISyncPublisher<TMessage>
{
    void Publish(in TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null);
}

public interface ISyncSubscriber<TMessage>
{
    int SubscriberCount
    {
        get;
    }
    bool TryGetLatest([MaybeNullWhen(false)] out TMessage message);
    PubSubSubscription Subscribe(SyncPubSubHandler<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
    PubSubSubscription Subscribe(Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
}

public interface ISyncPublisher<TKey, TMessage> where TKey : notnull
{
    void Publish(TKey key, in TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null);
}

public interface ISyncSubscriber<TKey, TMessage> where TKey : notnull
{
    int TotalSubscriberCount
    {
        get;
    }
    int GetSubscriberCount(TKey key);
    bool TryGetLatest(TKey key, [MaybeNullWhen(false)] out TMessage message);
    PubSubSubscription Subscribe(TKey key, SyncPubSubHandler<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
    PubSubSubscription Subscribe(TKey key, Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false);
}
