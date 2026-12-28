using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;

namespace Zendiator.Streaming;

internal sealed class StreamThread
{
    [ThreadStatic] private static StreamThread? t_current;

    internal static StreamThread Current => t_current ??= new();
    internal readonly int Id = Environment.CurrentManagedThreadId;
    internal volatile bool Entering;
}

internal static class StreamContext
{
    private static ExecutionContext? s_empty;
    private static int s_queued;

    internal static ExecutionContext? Empty
    {
        get
        {
            var empty = Volatile.Read(ref s_empty);
            if (empty is null && Interlocked.CompareExchange(ref s_queued, 1, 0) == 0)
                ThreadPool.UnsafeQueueUserWorkItem(static _ => Volatile.Write(ref s_empty, ExecutionContext.Capture()), null);
            return empty;
        }
    }
}

public abstract class PooledStreamCursor<TRequest, TItem, TCursor> : PooledStreamCursor<TRequest, TItem>
    where TCursor : PooledStreamCursor<TRequest, TItem, TCursor>, new()
{
    private static TCursor? s_available;

    public static TCursor Rent() => Interlocked.Exchange(ref s_available, null) ?? new TCursor();

    private protected sealed override void Return()
    {
        if (Interlocked.CompareExchange(ref s_available, (TCursor)this, null) is not null)
            Release();
    }
}

public abstract class PooledStreamCursor<TRequest, TItem> : IValueTaskSource<bool>, IValueTaskSource
{
    private const long Moving = 1, Disposing = 2, Disposed = 3, Local = 4, Generation = 8;
    private const byte InlineThreshold = 8;
    private long _state = Disposed;
    private StreamThread? _reader;
    private byte _consecutive;
    private bool _shared, _pendingProducer;
    private bool _started, _closed, _hasCurrent;
    private CancellationToken _token, _enumeration;
    private CancellationTokenSource? _combined;
    private CancellationTokenRegistration _apiRegistration, _enumerationRegistration;
    private ManualResetValueTaskSourceCore<bool> _completion;
    private ConfiguredValueTaskAwaitable<bool>.ConfiguredValueTaskAwaiter _pendingMove;
    private ConfiguredValueTaskAwaitable.ConfiguredValueTaskAwaiter _pendingClose;
    private AsyncIteratorMethodBuilder _continuation = AsyncIteratorMethodBuilder.Create();
    private ExecutionContext? _context;
    private bool _yielding, _wrapped;
    private YieldAwaitable.YieldAwaiter _yield;
    private readonly Lock _joinLock = new();
    private Exception? _error;
    private TaskCompletionSource? _joined;

    protected object Owner { get; private set; } = null!;
    protected TRequest Request { get; set; } = default!;
    protected CancellationToken Token
    {
        get => _token;
        private set => _token = value;
    }

    /// <summary>Set during construction when CurrentCore always returns BufferedCurrent.</summary>
    protected bool UsesBufferedCurrent
    {
        get; init;
    }

    /// <summary>Stores the last accepted item for a buffered cursor until the cursor is returned.</summary>
    protected TItem BufferedCurrent { get; set; } = default!;

    protected abstract ValueTask OpenAsync();
    protected abstract ValueTask<bool> MoveNextCoreAsync();
    protected abstract TItem CurrentCore
    {
        get;
    }
    protected abstract ValueTask CloseAsync(Exception? error);
    protected abstract void Clear();
    protected virtual bool IsolatesExecutionContext => true;
    protected virtual bool TryAcceptCurrent() => true;

    /// <summary>Advances a synchronous producer and applies its filters and maps, returning true for an accepted item.</summary>
    protected virtual bool TryAdvanceInline()
    {
        _hasCurrent = false;
        _pendingProducer = !AdvanceProducer();
        return _hasCurrent;
    }

    protected virtual bool WrapsItems => false;
    protected virtual ValueTask DisposeProducerAsync() => default;
    protected virtual void ClearProducer()
    {
    }
    private protected abstract void Return();

    internal long Initialize(object owner, TRequest request, CancellationToken api, CancellationToken enumeration)
    {
        var lease = (_state & -Generation) + Generation;
        Owner = owner;
        Request = request;
        Token = api;
        _enumeration = enumeration;
        Volatile.Write(ref _state, lease);
        return lease;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal TItem Current(long lease)
    {
        var state = Volatile.Read(ref _state);
        if (state != (lease | Local) && (state != lease || !_hasCurrent))
            ThrowUnavailable();
        var value = UsesBufferedCurrent ? BufferedCurrent : CurrentCore;
        if (Volatile.Read(ref _state) != state)
            ThrowUnavailable();
        return value;
    }

    private static void ThrowUnavailable() => throw new InvalidOperationException("Current is unavailable.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask<bool> MoveNextAsync(long lease)
    {
        if (_reader is { } reader && reader.Id == Environment.CurrentManagedThreadId)
        {
            reader.Entering = true;
            if (Volatile.Read(ref _reader) == reader && Volatile.Read(ref _state) == (lease | Local))
            {
                Volatile.Write(ref _state, lease | Moving);
                reader.Entering = false;
                if (ReadInline())
                {
                    Volatile.Write(ref _state, lease | Local);
                    return new(true);
                }
                return FinishInline();
            }
            reader.Entering = false;
        }
        return MoveShared(lease);
    }

    private bool ReadInline()
    {
        try
        {
            _token.ThrowIfCancellationRequested();
            return TryAdvanceInline();
        }
        catch (Exception error)
        {
            _error = error;
            return false;
        }
    }

    private ValueTask<bool> FinishInline()
    {
        _hasCurrent = false;
        _reader = null;
        if (_pendingProducer || _yielding)
        {
            _pendingProducer = false;
            return Pending();
        }
        return CloseMove(_error);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ValueTask<bool> MoveShared(long lease) =>
        _started && !IsolatesExecutionContext ? Advance(lease, inline: true) : IsolatedMove(lease);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask ConsumeAsync<TSink>(long lease, TSink sink) where TSink : IStreamSink<TItem>
    {
        try
        {
            if (!await IsolatedMove(lease).ConfigureAwait(false))
                return;
            while (await sink.OnNextAsync(CurrentCore, Token).ConfigureAwait(false))
            {
                ValueTask<bool> next;
                if (IsolatesExecutionContext)
                    next = IsolatedMove(lease);
                else
                {
                    _hasCurrent = false;
                    try
                    {
                        if (AdvanceProducer())
                        {
                            if (_hasCurrent)
                                continue;
                            return;
                        }
                        Volatile.Write(ref _state, lease | Moving);
                        next = Pending();
                    }
                    catch (Exception error)
                    {
                        Volatile.Write(ref _state, lease | Moving);
                        next = CloseMove(error);
                    }
                }
                if (!await next.ConfigureAwait(false))
                    return;
            }
        }
        finally
        {
            await DisposeAsync(lease).ConfigureAwait(false);
        }
    }

    private ValueTask<bool> IsolatedMove(long lease)
    {
        var step = new Move(this, lease);
        AsyncValueTaskMethodBuilder.Create().Start(ref step);
        return step.Result;
    }

    private struct Move(PooledStreamCursor<TRequest, TItem> cursor, long lease) : IAsyncStateMachine
    {
        public ValueTask<bool> Result;
        public void MoveNext() => Result = cursor.Advance(lease);
        public void SetStateMachine(IAsyncStateMachine stateMachine) => throw new NotSupportedException();
    }

    private long Enter(long lease, long operation)
    {
        var next = lease | operation;
        var local = lease | Local;
        var state = Interlocked.CompareExchange(ref _state, next, lease);
        if (state != local)
            return state;
        lock (_joinLock)
        {
            state = Volatile.Read(ref _state);
            if (state == local)
            {
                if (_reader is { } reader && reader.Id != Environment.CurrentManagedThreadId)
                {
                    _shared = true;
                    Volatile.Write(ref _reader, null);
                    Interlocked.MemoryBarrierProcessWide();
                    while (reader.Entering)
                        Thread.SpinWait(8);
                }
                state = Interlocked.CompareExchange(ref _state, next, local);
                if (state == local)
                    return lease;
            }
            return state == lease ? Interlocked.CompareExchange(ref _state, next, lease) : state;
        }
    }

    private ValueTask<bool> Advance(long lease, bool inline = false)
    {
        var state = Enter(lease, Moving);
        if (state != lease)
        {
            if (state == (lease | Moving) || state == (lease | Disposing))
                throw new InvalidOperationException("Await the preceding cursor operation before starting another.");
            return new(false);
        }
        if (inline && !_closed && !_wrapped && UsesBufferedCurrent && _reader is null)
        {
            if (!ReadInline())
                return FinishInline();
            _hasCurrent = true;
            Volatile.Write(ref _state, lease);
            return new(true);
        }
        return MoveCore(lease);
    }

    private ValueTask<bool> MoveCore(long lease)
    {
        if (_closed)
        {
            Volatile.Write(ref _state, lease);
            return new(false);
        }

        _hasCurrent = false;
        Exception? error = null;
        try
        {
            var first = !_started;
            if (first && !Open() || !AdvanceProducer())
                return Pending();
            if (_hasCurrent)
            {
                if (first && !_shared && !_wrapped && !IsolatesExecutionContext)
                {
                    _reader = StreamThread.Current;
                    _consecutive = 0;
                }
                if (_reader is { } reader)
                {
                    if (reader.Id != Environment.CurrentManagedThreadId)
                        _reader = null;
                    else if (++_consecutive == InlineThreshold)
                        lease |= Local;
                }
                Volatile.Write(ref _state, lease);
                return new(true);
            }
        }
        catch (Exception failure)
        {
            error = failure;
        }
        return CloseMove(error);
    }

    private ValueTask<bool> CloseMove(Exception? error)
    {
        var result = new ValueTask<bool>(this, _completion.Version);
        Close(error);
        return result;
    }

    private bool Open()
    {
        BindTokens();
        Token.ThrowIfCancellationRequested();
        _started = true;
        _wrapped = WrapsItems;
        var opening = OpenAsync();
        if (opening.IsCompleted)
        {
            opening.GetAwaiter().GetResult();
            return true;
        }
        _wrapped = true;
        _pendingMove = AwaitOpenAsync(opening).ConfigureAwait(false).GetAwaiter();
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool AdvanceProducer()
    {
        while (true)
        {
            Token.ThrowIfCancellationRequested();
            var next = MoveNextCoreAsync();
            if (!next.IsCompleted)
            {
                _pendingMove = next.ConfigureAwait(false).GetAwaiter();
                return false;
            }
            if (!next.Result)
                return !_yielding;
            if (TryAcceptCurrent())
            {
                _hasCurrent = true;
                return true;
            }
        }
    }

    private void BindTokens()
    {
        var api = Token;
        if (!api.CanBeCanceled)
            Token = _enumeration;
        else if (_enumeration.CanBeCanceled && _enumeration != api)
        {
            var combined = _combined ??= new CancellationTokenSource();
            Token = combined.Token;
            _apiRegistration = api.UnsafeRegister(Cancel, combined);
            _enumerationRegistration = _enumeration.UnsafeRegister(Cancel, combined);
        }

        static void Cancel(object? source) => ((CancellationTokenSource)source!).Cancel();
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> AwaitOpenAsync(ValueTask opening)
    {
        await opening.ConfigureAwait(false);
        Token.ThrowIfCancellationRequested();
        var moved = await MoveNextCoreAsync().ConfigureAwait(false);
        _wrapped = WrapsItems;
        return moved;
    }

    protected virtual bool ResumeProducer() => throw new NotSupportedException();

    protected ValueTask<bool> SuspendProducer(YieldAwaitable next)
    {
        if (_wrapped)
            return YieldWrappedAsync(next);
        _yielding = true;
        _yield = next.GetAwaiter();
        return default;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> YieldWrappedAsync(YieldAwaitable next)
    {
        await next;
        return ResumeProducer();
    }

    private ValueTask<bool> Pending()
    {
        _reader = null;
        var result = new ValueTask<bool>(this, _completion.Version);
        Suspend();
        return result;
    }

    private protected void Release() => _continuation.Complete();

    private void Suspend()
    {
        var context = ExecutionContext.Capture();
        var empty = StreamContext.Empty;
        if (context == null || context == empty)
        {
            Schedule();
            return;
        }
        _context = context;
        if (empty != null)
            ExecutionContext.Run(empty, static owner => ((PooledStreamCursor<TRequest, TItem>)owner!).Schedule(), this);
        else
        {
            using var flow = ExecutionContext.SuppressFlow();
            Schedule();
        }
    }

    private YieldWork? _work;

    private sealed class YieldWork(PooledStreamCursor<TRequest, TItem> owner) : IThreadPoolWorkItem
    {
        public void Execute() => new Continuation(owner).MoveNext();
    }

    private void Schedule()
    {
        if (_yielding && SynchronizationContext.Current == null && TaskScheduler.Current == TaskScheduler.Default)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_work ??= new(this), preferLocal: true);
            return;
        }
        var next = new Continuation(this);
        if (_closed)
            _continuation.AwaitUnsafeOnCompleted(ref _pendingClose, ref next);
        else if (_yielding)
            _continuation.AwaitUnsafeOnCompleted(ref _yield, ref next);
        else
            _continuation.AwaitUnsafeOnCompleted(ref _pendingMove, ref next);
    }

    private readonly struct Continuation(PooledStreamCursor<TRequest, TItem> cursor) : IAsyncStateMachine
    {
        public void MoveNext()
        {
            if (cursor._context is { } context)
                ExecutionContext.Run(context, static owner => ((PooledStreamCursor<TRequest, TItem>)owner!).Resume(), cursor);
            else
                cursor.Resume();
        }

        public void SetStateMachine(IAsyncStateMachine stateMachine) => throw new NotSupportedException();
    }

    private void Resume()
    {
        _context = null;
        if (_closed)
            CompleteClose();
        else
            CompleteMove();
    }

    private void CompleteMove()
    {
        var move = _pendingMove;
        _pendingMove = default;
        Exception? error = null;
        try
        {
            bool moved;
            if (_yielding)
            {
                _yielding = false;
                _yield.GetResult();
                moved = ResumeProducer();
            }
            else
                moved = move.GetResult();
            if (moved)
            {
                if (TryAcceptCurrent())
                    _hasCurrent = true;
                else if (!AdvanceProducer())
                {
                    Suspend();
                    return;
                }
            }
        }
        catch (Exception failure)
        {
            error = failure;
        }

        if (_hasCurrent)
            _completion.SetResult(true);
        else
            Close(error);
    }

    internal ValueTask DisposeAsync(long lease)
    {
        var state = Enter(lease, Disposing);
        if (state == (lease | Moving))
            throw new InvalidOperationException("Await the pending Move before disposing the cursor.");
        if (state == (lease | Disposing))
        {
            lock (_joinLock)
            {
                if (_state == state)
                    return new((_joined ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task);
            }
        }
        if (state != lease)
            return default;

        _hasCurrent = false;
        if (_closed || !_started)
        {
            Retire(null);
            Return();
            return default;
        }

        var result = new ValueTask(this, _completion.Version);
        Close(null);
        return result;
    }

    private void Close(Exception? error)
    {
        _closed = true;
        _error = error;
        try
        {
            _pendingClose = CloseCoreAsync(error).ConfigureAwait(false).GetAwaiter();
            if (!_pendingClose.IsCompleted)
            {
                Suspend();
                return;
            }
        }
        catch (Exception failure)
        {
            PublishClose(failure);
            return;
        }
        CompleteClose();
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask CloseCoreAsync(Exception? error)
    {
        try
        {
            if (_started)
            {
                try
                {
                    await DisposeProducerAsync().ConfigureAwait(false);
                }
                catch (Exception failure)
                {
                    error = failure;
                    throw;
                }
                finally
                {
                    await CloseAsync(error).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _apiRegistration.Dispose();
            _enumerationRegistration.Dispose();
            _apiRegistration = _enumerationRegistration = default;
            if (_combined is not null && !_combined.TryReset())
            {
                _combined.Dispose();
                _combined = null;
            }
        }
    }

    private void CompleteClose()
    {
        var error = _error;
        try
        {
            _pendingClose.GetResult();
        }
        catch (Exception failure)
        {
            error = failure;
        }
        PublishClose(error);
    }

    private void PublishClose(Exception? error)
    {
        _pendingClose = default;
        _error = null;
        if ((_state & Disposing) != 0)
            Retire(error);
        if (error is null)
            _completion.SetResult(false);
        else
            _completion.SetException(error);
    }

    private void Retire(Exception? error)
    {
        _reader = null;
        ClearProducer();
        Clear();
        if (UsesBufferedCurrent)
            BufferedCurrent = default!;
        Owner = null!;
        Request = default!;
        Token = _enumeration = default;
        _context = null;
        _pendingMove = default;
        _started = _closed = _yielding = false;

        TaskCompletionSource? joined;
        lock (_joinLock)
        {
            Volatile.Write(ref _state, _state | Disposed);
            joined = _joined;
            _joined = null;
        }

        if (error is null)
            joined?.TrySetResult();
        else if (error is OperationCanceledException canceled)
            joined?.TrySetCanceled(canceled.CancellationToken);
        else
            joined?.TrySetException(error);
    }

    bool IValueTaskSource<bool>.GetResult(short token)
    {
        if (_completion.GetStatus(token) == ValueTaskSourceStatus.Pending || (_state & Disposed) != Moving)
            throw new InvalidOperationException("The Move is not complete.");
        try
        {
            return _completion.GetResult(token);
        }
        finally
        {
            _completion.Reset();
            Volatile.Write(ref _state, _state & -Generation);
        }
    }

    void IValueTaskSource.GetResult(short token)
    {
        if (_completion.GetStatus(token) == ValueTaskSourceStatus.Pending || (_state & Disposed) != Disposed)
            throw new InvalidOperationException("The disposal is not complete.");
        try
        {
            _completion.GetResult(token);
        }
        finally
        {
            _completion.Reset();
            Return();
        }
    }

    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token) => _completion.GetStatus(token);
    ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _completion.GetStatus(token);

    void IValueTaskSource<bool>.OnCompleted(Action<object?> continuation, object? state, short token,
        ValueTaskSourceOnCompletedFlags flags) => _completion.OnCompleted(continuation, state, token, flags);

    void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token,
        ValueTaskSourceOnCompletedFlags flags) => _completion.OnCompleted(continuation, state, token, flags);
}
