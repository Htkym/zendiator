using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;

namespace Zendiator.Streaming;

public abstract class PooledStreamCursor<TRequest, TItem, TCursor> : PooledStreamCursor<TRequest, TItem>
    where TCursor : PooledStreamCursor<TRequest, TItem, TCursor>, new()
{
    private static TCursor? s_available;

    public static TCursor Rent() => Interlocked.Exchange(ref s_available, null) ?? new TCursor();

    private protected sealed override void Return() =>
        Interlocked.CompareExchange(ref s_available, (TCursor)this, null);
}

public abstract class PooledStreamCursor<TRequest, TItem> : IValueTaskSource<bool>, IValueTaskSource
{
    private const long Moving = 1, Disposing = 2, Disposed = 3, Generation = 4;
    private long _state = Disposed;
    private bool _started, _closed, _hasCurrent;
    private CancellationToken _enumeration;
    private CancellationTokenSource? _combined;
    private CancellationTokenRegistration _apiRegistration, _enumerationRegistration;
    private ManualResetValueTaskSourceCore<bool> _completion;
    private ConfiguredValueTaskAwaitable<bool>.ConfiguredValueTaskAwaiter _pendingMove;
    private ConfiguredValueTaskAwaitable.ConfiguredValueTaskAwaiter _pendingClose;
    private Action? _resumeMove, _resumeClose;
    private ExecutionContext? _context;
    private Exception? _error;
    private TaskCompletionSource? _joined;

    protected object Owner { get; private set; } = null!;
    protected TRequest Request { get; set; } = default!;
    protected CancellationToken Token { get; private set; }
    internal CancellationToken EffectiveToken => Token;

    protected abstract ValueTask OpenAsync();
    protected abstract ValueTask<bool> MoveNextCoreAsync();
    protected abstract TItem CurrentCore { get; }
    protected abstract ValueTask CloseAsync(Exception? error);
    protected abstract void Clear();
    protected virtual ValueTask DisposeProducerAsync() => default;
    protected virtual void ClearProducer() { }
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

    internal TItem Current(long lease)
    {
        if (Volatile.Read(ref _state) != lease || !_hasCurrent)
            throw new InvalidOperationException("Current is unavailable.");
        var value = CurrentCore;
        if (Volatile.Read(ref _state) != lease)
            throw new InvalidOperationException("Current is unavailable.");
        return value;
    }

    internal ValueTask<bool> MoveNextAsync(long lease)
    {
        var state = Interlocked.CompareExchange(ref _state, lease | Moving, lease);
        if (state != lease)
        {
            if (state == (lease | Moving) || state == (lease | Disposing))
                throw new InvalidOperationException("Await the preceding cursor operation before starting another.");
            return new(false);
        }
        if (_closed)
        {
            Volatile.Write(ref _state, lease);
            return new(false);
        }

        _hasCurrent = false;
        Exception? error = null;
        try
        {
            if (!_started)
            {
                BindTokens();
                Token.ThrowIfCancellationRequested();
                _started = true;
                var opening = OpenAsync();
                if (!opening.IsCompleted)
                    return Pending(AwaitOpenAsync(opening));
                opening.GetAwaiter().GetResult();
            }

            Token.ThrowIfCancellationRequested();
            var next = MoveNextCoreAsync();
            if (!next.IsCompleted)
                return Pending(next);
            if (next.GetAwaiter().GetResult())
            {
                _hasCurrent = true;
                Volatile.Write(ref _state, lease);
                return new(true);
            }
        }
        catch (Exception failure)
        {
            error = failure;
        }
        _completion.Reset();
        var result = new ValueTask<bool>(this, _completion.Version);
        Close(error);
        return result;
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
        return await MoveNextCoreAsync().ConfigureAwait(false);
    }

    private ValueTask<bool> Pending(ValueTask<bool> move)
    {
        _completion.Reset();
        var result = new ValueTask<bool>(this, _completion.Version);
        _context = ExecutionContext.Capture();
        _pendingMove = move.ConfigureAwait(false).GetAwaiter();
        _pendingMove.UnsafeOnCompleted(_resumeMove ??= ResumeMove);
        return result;
    }

    private void ResumeMove()
    {
        if (_context is { } context)
            ExecutionContext.Run(context, static cursor => ((PooledStreamCursor<TRequest, TItem>)cursor!).CompleteMove(), this);
        else
            CompleteMove();
    }

    private void CompleteMove()
    {
        _context = null;
        var move = _pendingMove;
        _pendingMove = default;
        Exception? error = null;
        try
        {
            _hasCurrent = move.GetResult();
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
        var state = Interlocked.CompareExchange(ref _state, lease | Disposing, lease);
        if (state == (lease | Moving))
            throw new InvalidOperationException("Await the pending Move before disposing the cursor.");
        if (state == (lease | Disposing))
        {
            lock (this)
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

        _completion.Reset();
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
                _pendingClose.UnsafeOnCompleted(_resumeClose ??= CompleteClose);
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
        ClearProducer();
        Clear();
        Owner = null!;
        Request = default!;
        Token = _enumeration = default;
        _context = null;
        _pendingMove = default;
        _started = _closed = false;

        TaskCompletionSource? joined;
        lock (this)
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
        if (_completion.GetStatus(token) == ValueTaskSourceStatus.Pending || (_state & Moving) == 0)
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
