using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Zendiator.PubSub;

internal readonly record struct TopicOptions(PublishStrategy Strategy, bool ReplayLatest, bool Telemetry);

internal class TopicCore<TMessage>(TopicOptions options, object? gate = null) : IDisposable
{
    private readonly object _gate = gate ?? new();
    private object? _state;
    private long _version;
    private SubNode? _pool;
    private int _pooled;
    private bool _hasLatest;
    private TMessage? _latest;

    private sealed class SubNode : SubscriptionNode
    {
        internal TopicCore<TMessage>? Owner;
        internal SubNode? Next;
        internal Func<TMessage, CancellationToken, ValueTask>? Async;
        internal Action<TMessage>? Action;
        internal SyncPubSubHandler<TMessage>? Sync;
        internal PubSubFilter<TMessage>? Filter;
        internal PubSubScopeTracker? Tracker;
        internal PubSubStream<TMessage>.Reader? Stream;

        internal override void Remove(long version) => Volatile.Read(ref Owner)?.Remove(this, version);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool CanDeliver(long version) => Volatile.Read(ref Alive) != 0 && Volatile.Read(ref Version) <= version;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Accept(long version, in TMessage message)
        {
            var filter = Volatile.Read(ref Filter);
            return CanDeliver(version) && (filter == null || filter(in message) && CanDeliver(version));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ValueTask Invoke(long version, in TMessage message, CancellationToken token)
        {
            var handler = Volatile.Read(ref Async);
            if (handler != null)
                return Accept(version, message) ? handler(message, token) : default;
            var sync = Volatile.Read(ref Sync);
            var action = Volatile.Read(ref Action);
            if (Accept(version, message))
            {
                if (sync != null)
                    sync(in message);
                else
                    action?.Invoke(message);
            }
            return default;
        }
    }

    internal int SubscriberCount => Volatile.Read(ref _state) switch
    {
        SubNode[] nodes => nodes.Length,
        SubNode => 1,
        _ => 0
    };

    internal bool TryGetLatest([MaybeNullWhen(false)] out TMessage message)
    {
        lock (_gate)
        {
            message = _latest!;
            return _hasLatest;
        }
    }

    internal PubSubSubscription Subscribe(Delegate handler, PubSubFilter<TMessage>? filter, bool replayLatest,
        PubSubScopeTracker? tracker, PubSubStream<TMessage>.Reader? stream = null)
    {
        Pending pending;
        lock (_gate)
            pending = Register(handler, filter, replayLatest, tracker, stream);
        return pending.Start();
    }

    internal Pending Register(Delegate handler, PubSubFilter<TMessage>? filter, bool replayLatest,
        PubSubScopeTracker? tracker, PubSubStream<TMessage>.Reader? stream)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ObjectDisposedException.ThrowIf(_state == this, this);
        if (replayLatest && !options.ReplayLatest)
            throw new InvalidOperationException("Enable replayLatest when registering this topic.");

        var node = _pool ?? new SubNode();
        Volatile.Write(ref _version, checked(_version + 1));
        Volatile.Write(ref node.Version, _version);
        node.Owner = this;
        var subscription = new PubSubSubscription(node);
        if (tracker != null && !tracker.TryTrack(subscription))
        {
            node.Owner = null;
            throw new ObjectDisposedException(nameof(PubSubScopeTracker));
        }
        if (_pool != null)
        {
            _pool = node.Next;
            node.Next = null;
            _pooled--;
        }
        node.Tracker = tracker;
        node.Stream = stream;
        if (stream != null)
            stream.Subscription = subscription;
        if (handler is Func<TMessage, CancellationToken, ValueTask> asyncHandler)
            node.Async = asyncHandler;
        else if (handler is SyncPubSubHandler<TMessage> sync)
            node.Sync = sync;
        else
            node.Action = (Action<TMessage>)handler;
        node.Filter = filter;
        Volatile.Write(ref node.Alive, 1);
        Volatile.Write(ref _state, _state switch
        {
            null => node,
            SubNode single => new[] { single, node },
            _ => (SubNode[])[.. (SubNode[])_state, node]
        });
        OnCountChanged(1);
        return new(subscription, options.Telemetry, replayLatest && _hasLatest, _latest);
    }

    internal readonly struct Pending(PubSubSubscription subscription, bool telemetry, bool replay, TMessage? latest)
    {
        internal PubSubSubscription Start()
        {
            if (telemetry)
                PubSubTelemetry.Subscriptions.Add(1);
            if (replay)
                Replay();
            return subscription;
        }

        private void Replay()
        {
            try
            {
                var operation = ((SubNode)subscription.Node!).Invoke(subscription.Version, latest!, default);
                if (operation.IsCompleted)
                    operation.GetAwaiter().GetResult();
                else
                    _ = FinishReplayAsync(operation, subscription);
            }
            catch
            {
                subscription.Dispose();
                throw;
            }
        }

        private static async Task FinishReplayAsync(ValueTask pending, PubSubSubscription subscription)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch
            {
                subscription.Dispose();
            }
        }
    }

    protected virtual void OnCountChanged(int delta)
    {
    }

    private void Remove(SubNode node, long version)
    {
        lock (_gate)
        {
            if (node.Version != version || Interlocked.Exchange(ref node.Alive, 0) == 0)
                return;
            if (_state is SubNode[] nodes)
            {
                if (nodes.Length == 2)
                    Volatile.Write(ref _state, nodes[nodes[0] == node ? 1 : 0]);
                else
                {
                    var index = Array.IndexOf(nodes, node);
                    var next = new SubNode[nodes.Length - 1];
                    Array.Copy(nodes, next, index);
                    Array.Copy(nodes, index + 1, next, index, next.Length - index);
                    Volatile.Write(ref _state, next);
                }
            }
            else
                Volatile.Write(ref _state, null);
            Clear(node);
            if (_pooled < 32)
            {
                node.Next = _pool;
                _pool = node;
                _pooled++;
            }
            OnCountChanged(-1);
        }
        if (options.Telemetry)
            PubSubTelemetry.Subscriptions.Add(-1);
    }

    private static void Clear(SubNode node)
    {
        node.Tracker?.Untrack(new PubSubSubscription(node));
        node.Stream?.Complete();
        node.Owner = null;
        node.Async = null;
        node.Sync = null;
        node.Action = null;
        node.Filter = null;
        node.Tracker = null;
        node.Stream = null;
    }

    public void Dispose()
    {
        int count;
        lock (_gate)
        {
            var state = _state;
            if (state == this)
                return;
            count = SubscriberCount;
            Volatile.Write(ref _state, this);
            for (var i = 0; i < count; i++)
            {
                var node = state is SubNode[] nodes ? nodes[i] : (SubNode)state!;
                Interlocked.Exchange(ref node.Alive, 0);
                Clear(node);
            }
            _pool = null;
            _latest = default;
            _hasLatest = false;
        }
        if (options.Telemetry && count != 0)
            PubSubTelemetry.Subscriptions.Add(-count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask Publish(in TMessage message, CancellationToken token, PublishStrategy? strategy)
    {
        var version = Volatile.Read(ref _version);
        var state = Volatile.Read(ref _state);
        if (state is null && !options.ReplayLatest && !options.Telemetry && !token.IsCancellationRequested &&
            (uint)strategy.GetValueOrDefault() <= (uint)PublishStrategy.ParallelWhenAll)
            return default;
        return Dispatch(state, version, message, token, strategy);
    }

    private object? Remember(in TMessage message, out long version)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_state == this, this);
            _latest = message;
            _hasLatest = true;
            version = _version;
            return _state;
        }
    }

    private ValueTask Dispatch(object? state, long version, in TMessage message, CancellationToken token, PublishStrategy? strategy)
    {
        ObjectDisposedException.ThrowIf(state == this, this);
        token.ThrowIfCancellationRequested();
        var mode = strategy ?? options.Strategy;
        if ((uint)mode > (uint)PublishStrategy.ParallelWhenAll)
            throw new ArgumentOutOfRangeException(nameof(strategy));
        if (options.ReplayLatest)
            state = Remember(message, out version);
        if (options.Telemetry)
            PubSubTelemetry.Published.Add(1);
        if (state is null)
            return default;
        if (mode != PublishStrategy.SequentialStopOnFirstError)
            return PublishAllAsync(state, version, message, token, mode);
        if (state is SubNode single)
            return single.Invoke(version, message, token);

        var nodes = (SubNode[])state;
        for (var i = 0; i < nodes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var pending = nodes[i].Invoke(version, message, token);
            if (!pending.IsCompletedSuccessfully)
                return ContinueAsync(pending, nodes, i + 1, version, message, token);
            pending.GetAwaiter().GetResult();
        }
        return default;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private static async ValueTask ContinueAsync(ValueTask pending, SubNode[] nodes, int index, long version,
        TMessage message, CancellationToken token)
    {
        await pending.ConfigureAwait(false);
        for (; index < nodes.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            await nodes[index].Invoke(version, message, token).ConfigureAwait(false);
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private static async ValueTask PublishAllAsync(object state, long version, TMessage message,
        CancellationToken token, PublishStrategy mode)
    {
        var nodes = state as SubNode[];
        var count = nodes?.Length ?? 1;
        var batch = new PublishBatch(count);
        for (var i = 0; i < count; i++)
        {
            try
            {
                var pending = (nodes?[i] ?? (SubNode)state).Invoke(version, message, token);
                if (mode == PublishStrategy.ParallelWhenAll)
                    batch.Add(pending);
                else
                    await pending.ConfigureAwait(false);
            }
            catch (Exception error)
            {
                batch.Fail(error);
            }
        }
        await batch.CompleteAsync().ConfigureAwait(false);
    }
}

internal sealed class Publisher<TMessage>(TopicCore<TMessage> topic) : IPublisher<TMessage>
{
    public ValueTask PublishAsync(TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null) =>
        topic.Publish(message, cancellationToken, strategy);
}

internal sealed class SyncPublisher<TMessage>(TopicCore<TMessage> topic) : ISyncPublisher<TMessage>
{
    public void Publish(in TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null) =>
        topic.Publish(in message, cancellationToken, strategy).GetAwaiter().GetResult();
}

internal sealed class Subscriber<TMessage>(TopicCore<TMessage> topic, PubSubScopeTracker? tracker) : ISubscriber<TMessage>
{
    public int SubscriberCount => topic.SubscriberCount;

    public bool TryGetLatest([MaybeNullWhen(false)] out TMessage message) => topic.TryGetLatest(out message);

    public PubSubSubscription Subscribe(Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(handler, filter, replayLatest, tracker);

    public PubSubSubscription SubscribeAsync(Func<TMessage, CancellationToken, ValueTask> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(handler, filter, replayLatest, tracker);

    public IAsyncEnumerable<TMessage> StreamAsync(PubSubStreamOptions options = default, PubSubFilter<TMessage>? filter = null, CancellationToken cancellationToken = default) =>
        new PubSubStream<TMessage>(options, cancellationToken, reader =>
            topic.Subscribe(reader.WriteAsync, filter, options.ReplayLatest, tracker, reader));
}

internal sealed class SyncSubscriber<TMessage>(TopicCore<TMessage> topic, PubSubScopeTracker? tracker) : ISyncSubscriber<TMessage>
{
    public int SubscriberCount => topic.SubscriberCount;

    public bool TryGetLatest([MaybeNullWhen(false)] out TMessage message) => topic.TryGetLatest(out message);

    public PubSubSubscription Subscribe(SyncPubSubHandler<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(handler, filter, replayLatest, tracker);

    public PubSubSubscription Subscribe(Action<TMessage> handler, PubSubFilter<TMessage>? filter = null, bool replayLatest = false) =>
        topic.Subscribe(handler, filter, replayLatest, tracker);
}
