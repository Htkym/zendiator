using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Zendiator.PubSub;

internal readonly record struct TopicOptions(PublishStrategy Strategy, bool ReplayLatest, bool Telemetry);

internal class TopicCore<TMessage>(TopicOptions options, object? gate = null)
{
    private readonly object _gate = gate ?? new();
    private object? _state;
    private readonly bool _observeEmpty = options.ReplayLatest || options.Telemetry;
    private long _version;
    private long _activeVersion = options.ReplayLatest || options.Telemetry ? 1 : 0;
    private SubNode? _first;
    private SubNode? _pool;
    private int _pooled;
    private bool _hasLatest;
    private TMessage? _latest;

    private sealed class SubNode : SubscriptionNode
    {
        internal Func<TMessage, CancellationToken, ValueTask>? Async;
        internal PubSubFilter<TMessage>? Filter;
        internal Action<TMessage>? Action;
        internal SyncPubSubHandler<TMessage>? Sync;
        internal TopicCore<TMessage>? Owner;
        internal SubNode? Next;
        internal PubSubScopeTracker? Tracker;
        internal PubSubStream<TMessage>.Reader? Stream => Async?.Target as PubSubStream<TMessage>.Reader;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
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
        internal ValueTask Invoke(long version, in TMessage message, CancellationToken token) =>
            TryInvokeSync(version, message, out var handler) ? default : handler(message, token);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryInvokeSync(long version, in TMessage message,
            [NotNullWhen(false)] out Func<TMessage, CancellationToken, ValueTask>? handler)
        {
            handler = Volatile.Read(ref Async);
            if (handler != null)
                return !Accept(version, message);
            InvokeSync(version, message);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryInvokeSmall(long version, TMessage message,
            [NotNullWhen(false)] out Func<TMessage, CancellationToken, ValueTask>? handler) =>
            TryInvokeSync(version, in message, out handler);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void InvokeSync(long version, in TMessage message)
        {
            var action = Volatile.Read(ref Action);
            if (action != null)
            {
                if (Accept(version, message))
                    action(message);
                return;
            }
            var sync = Volatile.Read(ref Sync);
            if (sync != null && Accept(version, message))
                sync(in message);
        }
    }

    internal long ActiveVersion => Volatile.Read(ref _activeVersion);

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
        PubSubScopeTracker? tracker)
    {
        Pending pending;
        Monitor.Enter(_gate);
        try
        {
            pending = Register(handler, filter, replayLatest, tracker);
        }
        finally
        {
            Monitor.Exit(_gate);
        }
        return pending.Start();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Pending Register(Delegate handler, PubSubFilter<TMessage>? filter, bool replayLatest,
        PubSubScopeTracker? tracker)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ObjectDisposedException.ThrowIf(_state == this, this);
        if (replayLatest && !options.ReplayLatest)
            throw new InvalidOperationException("Enable replayLatest when registering this topic.");

        var node = _first ??= new SubNode();
        if (node.Owner != null)
            node = _pool ?? new SubNode();
        _version = checked(_version + 1);
        Volatile.Write(ref node.Version, _version);
        node.Owner = this;
        var subscription = new PubSubSubscription(node);
        if (tracker != null)
        {
            if (!tracker.TryTrack(subscription))
            {
                node.Owner = null;
                throw new ObjectDisposedException(nameof(PubSubScopeTracker));
            }
            node.Tracker = tracker;
        }
        if (node == _pool)
        {
            _pool = node.Next;
            if (_pool != null)
                node.Next = null;
            _pooled--;
        }
        if (handler is Action<TMessage> action)
            node.Action = action;
        else if (handler is SyncPubSubHandler<TMessage> sync)
            node.Sync = sync;
        else
        {
            node.Async = (Func<TMessage, CancellationToken, ValueTask>)handler;
            if (node.Stream is { } stream)
                stream.Subscription = subscription;
        }
        if (filter != null)
            node.Filter = filter;
        Volatile.Write(ref node.Alive, 1);
        Volatile.Write(ref _activeVersion, _version);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Remove(SubNode node, long version)
    {
        Monitor.Enter(_gate);
        try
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
            {
                Volatile.Write(ref _state, null);
                if (!_observeEmpty)
                    Volatile.Write(ref _activeVersion, 0);
            }
            Clear(node);
            if (node != _first && _pooled < 31)
            {
                if (_pool != null)
                    node.Next = _pool;
                _pool = node;
                _pooled++;
            }
            OnCountChanged(-1);
        }
        finally
        {
            Monitor.Exit(_gate);
        }
        if (options.Telemetry)
            PubSubTelemetry.Subscriptions.Add(-1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Clear(SubNode node)
    {
        if (node.Tracker is { } tracker)
        {
            tracker.Untrack(new PubSubSubscription(node));
            node.Tracker = null;
        }
        node.Owner = null;
        if (node.Action != null)
            node.Action = null;
        else if (node.Sync != null)
            node.Sync = null;
        else
        {
            node.Stream?.Complete();
            node.Async = null;
        }
        if (node.Filter != null)
            node.Filter = null;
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
            Volatile.Write(ref _activeVersion, long.MaxValue);
            for (var i = 0; i < count; i++)
            {
                var node = state is SubNode[] nodes ? nodes[i] : (SubNode)state!;
                Interlocked.Exchange(ref node.Alive, 0);
                Clear(node);
            }
            _first = null;
            _pool = null;
            _latest = default;
            _hasLatest = false;
        }
        if (options.Telemetry && count != 0)
            PubSubTelemetry.Subscriptions.Add(-count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask PublishSmall(long version, TMessage message, CancellationToken token, PublishStrategy? strategy)
    {
        if (!token.CanBeCanceled && !strategy.HasValue && !_observeEmpty && options.Strategy == PublishStrategy.SequentialStopOnFirstError)
        {
            var state = Volatile.Read(ref _state);
            if (state is SubNode single)
                return single.TryInvokeSmall(version, message, out var handler) ? default : handler(message, default);
            if (state is SubNode[] nodes)
                return Sequential(nodes, version, in message, default);
        }
        return PublishByValue(message, token, strategy);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ValueTask PublishByValue(TMessage message, CancellationToken token, PublishStrategy? strategy) =>
        Publish(in message, token, strategy);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask Publish(in TMessage message, CancellationToken token, PublishStrategy? strategy)
    {
        var version = ActiveVersion;
        if (version == 0 && !token.IsCancellationRequested &&
            (uint)strategy.GetValueOrDefault() <= (uint)PublishStrategy.ParallelWhenAll)
            return default;
        return Dispatch(Volatile.Read(ref _state), version, message, token, strategy);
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ValueTask Dispatch(object? state, long version, in TMessage message, CancellationToken token, PublishStrategy? strategy)
    {
        var mode = strategy ?? options.Strategy;
        if (!_observeEmpty && !token.CanBeCanceled && state != this && mode == PublishStrategy.SequentialStopOnFirstError)
            return Sequential(state, version, message, default);
        return PublishConfigured(state, version, message, token, mode);
    }

    private ValueTask PublishConfigured(object? state, long version, in TMessage message, CancellationToken token, PublishStrategy strategy)
    {
        ObjectDisposedException.ThrowIf(state == this, this);
        token.ThrowIfCancellationRequested();
        if ((uint)strategy > (uint)PublishStrategy.ParallelWhenAll)
            throw new ArgumentOutOfRangeException(nameof(strategy));
        if (options.ReplayLatest)
            state = Remember(message, out version);
        if (options.Telemetry)
            PubSubTelemetry.Published.Add(1);
        if (strategy == PublishStrategy.SequentialStopOnFirstError)
            return Sequential(state, version, message, token);
        return state is null ? default : PublishAllAsync(state, version, message, token, strategy);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ValueTask Sequential(object? state, long version, in TMessage message, CancellationToken token)
    {
        if (state is null)
            return default;
        if (state is SubNode single)
            return single.Invoke(version, message, token);

        return Sequential((SubNode[])state, version, in message, token);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ValueTask Sequential(SubNode[] nodes, long version, in TMessage message, CancellationToken token)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            if (token.IsCancellationRequested)
                throw new OperationCanceledException(token);
            if (Unsafe.SizeOf<TMessage>() <= IntPtr.Size
                ? nodes[i].TryInvokeSmall(version, message, out var handler)
                : nodes[i].TryInvokeSync(version, in message, out handler))
                continue;
            var pending = handler(message, token);
            if (pending == default)
                continue;
            if (!TryComplete(pending))
                return ContinueAsync(pending, nodes, i + 1, version, message, token);
        }
        return default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryComplete(ValueTask pending)
    {
        if (!pending.IsCompletedSuccessfully)
            return false;
        pending.GetAwaiter().GetResult();
        return true;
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

internal sealed class TopicLifetime<TMessage>(TopicOptions options) : IDisposable
{
    internal readonly Publisher<TMessage> Publisher = new(options);

    public void Dispose() => Publisher.Dispose();
}

internal sealed class TransientPublisher<TMessage>(Publisher<TMessage> publisher) : IPublisher<TMessage>
{
    public ValueTask PublishAsync(TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null) =>
        publisher.PublishAsync(message, cancellationToken, strategy);
}

internal sealed class Publisher<TMessage>(TopicOptions settings) : TopicCore<TMessage>(settings), IPublisher<TMessage>
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PublishOperation PublishAsync(TMessage message)
    {
        if (Unsafe.SizeOf<TMessage>() > IntPtr.Size)
            return new(Publish(in message, default, null));
        var version = ActiveVersion;
        if (version == 0)
            return default;
        return new(PublishSmall(version, message, default, null));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask PublishAsync(TMessage message, CancellationToken cancellationToken = default, PublishStrategy? strategy = null)
    {
        if (Unsafe.SizeOf<TMessage>() > IntPtr.Size)
            return Publish(in message, cancellationToken, strategy);
        var version = ActiveVersion;
        if (version == 0 && !cancellationToken.CanBeCanceled && !strategy.HasValue)
            return default;
        return PublishSmall(version, message, cancellationToken, strategy);
    }
}

internal sealed class SyncTopic<TMessage>(TopicOptions settings) : TopicCore<TMessage>(settings), IDisposable;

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
            topic.Subscribe(reader.WriteAsync, filter, options.ReplayLatest, tracker));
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
