using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Zendiator.PubSub;

internal sealed class KeyedTopicCore<TKey, TMessage>(TopicOptions options) : IDisposable where TKey : notnull
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<TKey, TopicCore<TMessage>> _topics = new();
    private readonly TopicCore<TMessage> _empty = new(options);
    private volatile Entry? _recent;
    private int _count;
    private volatile bool _disposed;

    private sealed class Entry(KeyedTopicCore<TKey, TMessage> owner, TKey key, TopicOptions settings)
        : TopicCore<TMessage>(settings, owner._gate)
    {
        internal bool Matches(TKey other) => EqualityComparer<TKey>.Default.Equals(key, other);

        protected override void OnCountChanged(int delta)
        {
            if (owner._disposed)
                return;
            owner._count += delta;
            if (delta < 0 && !owner.ReplayLatest && SubscriberCount == 0)
            {
                if (owner._recent == this)
                    owner._recent = null;
                owner._topics.TryRemove(key, out _);
            }
        }
    }

    private bool ReplayLatest => options.ReplayLatest;

    internal int TotalSubscriberCount => Volatile.Read(ref _count);

    internal int GetSubscriberCount(TKey key) => _topics.TryGetValue(key, out var topic) ? topic.SubscriberCount : 0;

    internal bool TryGetLatest(TKey key, [MaybeNullWhen(false)] out TMessage message)
    {
        if (_topics.TryGetValue(key, out var topic))
            return topic.TryGetLatest(out message);
        message = default;
        return false;
    }

    private TopicCore<TMessage> GetOrCreate(TKey key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_topics.TryGetValue(key, out var topic))
            _topics[key] = topic = new Entry(this, key, options);
        return topic;
    }

    internal PubSubSubscription Subscribe(TKey key, Delegate handler, PubSubFilter<TMessage>? filter,
        bool replayLatest, PubSubScopeTracker? tracker)
    {
        TopicCore<TMessage>.Pending pending;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var existing = _topics.TryGetValue(key, out var topic);
            topic ??= new Entry(this, key, options);
            pending = topic.Register(handler, filter, replayLatest, tracker);
            if (!existing)
                _topics[key] = topic;
            _recent = (Entry)topic;
        }
        return pending.Start();
    }

    internal ValueTask Publish(TKey key, in TMessage message, CancellationToken token, PublishStrategy? strategy)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_recent is { } recent && recent.Matches(key))
            return Unsafe.SizeOf<TMessage>() <= IntPtr.Size
                ? recent.PublishSmall(recent.ActiveVersion, message, token, strategy)
                : recent.Publish(message, token, strategy);
        return PublishOther(key, message, token, strategy);
    }

    private ValueTask PublishOther(TKey key, in TMessage message, CancellationToken token, PublishStrategy? strategy)
    {
        if (!_topics.TryGetValue(key, out var topic))
        {
            if (!options.ReplayLatest)
                return _empty.Publish(message, token, strategy);
            token.ThrowIfCancellationRequested();
            if ((uint)strategy.GetValueOrDefault() > (uint)PublishStrategy.ParallelWhenAll)
                throw new ArgumentOutOfRangeException(nameof(strategy));
            lock (_gate)
                topic = GetOrCreate(key);
        }
        return topic.Publish(message, token, strategy);
    }

    public void Dispose()
    {
        ICollection<TopicCore<TMessage>> topics;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            topics = _topics.Values;
            _topics.Clear();
            _recent = null;
            _count = 0;
        }
        foreach (var topic in topics)
            topic.Dispose();
        _empty.Dispose();
    }
}

internal sealed class Publisher<TKey, TMessage>(KeyedTopicCore<TKey, TMessage> topic) : IPublisher<TKey, TMessage> where TKey : notnull
{
    public ValueTask PublishAsync(TKey key, TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null) =>
        topic.Publish(key, message, cancellationToken, strategy);
}

internal sealed class SyncPublisher<TKey, TMessage>(KeyedTopicCore<TKey, TMessage> topic) : ISyncPublisher<TKey, TMessage> where TKey : notnull
{
    public void Publish(TKey key, in TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null) =>
        topic.Publish(key, in message, cancellationToken, strategy).GetAwaiter().GetResult();
}

internal sealed class Subscriber<TKey, TMessage>(KeyedTopicCore<TKey, TMessage> topic, PubSubScopeTracker? tracker)
    : ISubscriber<TKey, TMessage> where TKey : notnull
{
    public int TotalSubscriberCount => topic.TotalSubscriberCount;

    public int GetSubscriberCount(TKey key) => topic.GetSubscriberCount(key);

    public bool TryGetLatest(TKey key, [MaybeNullWhen(false)] out TMessage message) => topic.TryGetLatest(key, out message);

    public PubSubSubscription Subscribe(TKey key, Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(key, handler, filter, replayLatest, tracker);

    public PubSubSubscription SubscribeAsync(TKey key, Func<TMessage, CancellationToken, ValueTask> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(key, handler, filter, replayLatest, tracker);

    public IAsyncEnumerable<TMessage> StreamAsync(TKey key, PubSubStreamOptions options = default, PubSubFilter<TMessage>? filter = null, CancellationToken cancellationToken = default) =>
        new PubSubStream<TMessage>(options, cancellationToken, reader =>
            topic.Subscribe(key, reader.WriteAsync, filter, options.ReplayLatest, tracker));
}

internal sealed class SyncSubscriber<TKey, TMessage>(KeyedTopicCore<TKey, TMessage> topic, PubSubScopeTracker? tracker)
    : ISyncSubscriber<TKey, TMessage> where TKey : notnull
{
    public int TotalSubscriberCount => topic.TotalSubscriberCount;

    public int GetSubscriberCount(TKey key) => topic.GetSubscriberCount(key);

    public bool TryGetLatest(TKey key, [MaybeNullWhen(false)] out TMessage message) => topic.TryGetLatest(key, out message);

    public PubSubSubscription Subscribe(TKey key, SyncPubSubHandler<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(key, handler, filter, replayLatest, tracker);

    public PubSubSubscription Subscribe(TKey key, Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(key, handler, filter, replayLatest, tracker);
}
