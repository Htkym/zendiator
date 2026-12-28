using System.Runtime.CompilerServices;

namespace Zendiator.Streaming;

public readonly struct PooledStream<TRequest, TItem> : IAsyncEnumerable<TItem>
{
    private readonly object _owner;
    private readonly TRequest _request;
    private readonly CancellationToken _token;
    private readonly CancellationToken _enumeration;
    private readonly Func<PooledStreamCursor<TRequest, TItem>> _rent;

    public PooledStream(object owner, TRequest request, CancellationToken token, Func<PooledStreamCursor<TRequest, TItem>> rent)
    {
        _owner = owner;
        _request = request;
        _token = token;
        _rent = rent;
    }

    public PooledStream<TRequest, TItem> WithCancellation(CancellationToken cancellationToken) =>
        new(this, cancellationToken);

    private PooledStream(PooledStream<TRequest, TItem> source, CancellationToken token)
    {
        this = source;
        _enumeration = token;
    }

    public ConfiguredStream ConfigureAwait(bool continueOnCapturedContext) => new(this, continueOnCapturedContext);

    public Enumerator GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        var cursor = _rent();
        return new(cursor, cursor.Initialize(_owner, _request, _token,
            cancellationToken.CanBeCanceled ? cancellationToken : _enumeration));
    }

    IAsyncEnumerator<TItem> IAsyncEnumerable<TItem>.GetAsyncEnumerator(CancellationToken cancellationToken) =>
        GetAsyncEnumerator(cancellationToken);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask ConsumeAsync<TSink>(TSink sink) where TSink : IStreamSink<TItem>
    {
        ArgumentNullException.ThrowIfNull(sink);
        var cursor = _rent();
        var lease = cursor.Initialize(_owner, _request, _token, _enumeration);
        await cursor.ConsumeAsync(lease, sink).ConfigureAwait(false);
    }

    public readonly struct Enumerator : IAsyncEnumerator<TItem>
    {
        internal readonly PooledStreamCursor<TRequest, TItem> Cursor;
        internal readonly long Lease;

        internal Enumerator(PooledStreamCursor<TRequest, TItem> cursor, long lease)
        {
            Cursor = cursor;
            Lease = lease;
        }

        public TItem Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Cursor.Current(Lease);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ValueTask<bool> MoveNextAsync() => Cursor.MoveNextAsync(Lease);
        public ValueTask DisposeAsync() => Cursor.DisposeAsync(Lease);
    }

    public readonly struct ConfiguredStream(PooledStream<TRequest, TItem> source, bool capture)
    {
        public ConfiguredStream WithCancellation(CancellationToken token) => new(source.WithCancellation(token), capture);

        public ConfiguredEnumerator GetAsyncEnumerator() => new(source.GetAsyncEnumerator(), capture);

        public readonly struct ConfiguredEnumerator(Enumerator cursor, bool capture)
        {
            private const long CaptureContext = 1;
            private readonly PooledStreamCursor<TRequest, TItem> _cursor = cursor.Cursor;
            private readonly long _leaseAndCapture = cursor.Lease | (capture ? CaptureContext : 0);
            private long Lease => _leaseAndCapture & ~CaptureContext;
            private bool Capture => (_leaseAndCapture & CaptureContext) != 0;

            public TItem Current => _cursor.Current(Lease);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public ConfiguredValueTaskAwaitable<bool> MoveNextAsync()
            {
                var captureContext = Capture;
                var lease = Lease;
                return _cursor.MoveNextAsync(lease).ConfigureAwait(captureContext);
            }

            public ConfiguredValueTaskAwaitable DisposeAsync() => _cursor.DisposeAsync(Lease).ConfigureAwait(Capture);
        }
    }
}
