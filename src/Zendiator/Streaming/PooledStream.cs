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
        var cursor = GetAsyncEnumerator();
        try
        {
            while (await cursor.MoveNextAsync().ConfigureAwait(false))
            {
                if (!await sink.OnNextAsync(cursor.Current, cursor.Token).ConfigureAwait(false))
                    break;
            }
        }
        finally
        {
            await cursor.DisposeAsync().ConfigureAwait(false);
        }
    }

    public readonly struct Enumerator : IAsyncEnumerator<TItem>
    {
        private readonly PooledStreamCursor<TRequest, TItem> _cursor;
        private readonly long _lease;

        internal Enumerator(PooledStreamCursor<TRequest, TItem> cursor, long lease)
        {
            _cursor = cursor;
            _lease = lease;
        }

        internal CancellationToken Token => _cursor.EffectiveToken;
        public TItem Current => _cursor.Current(_lease);
        public ValueTask<bool> MoveNextAsync() => _cursor.MoveNextAsync(_lease);
        public ValueTask DisposeAsync() => _cursor.DisposeAsync(_lease);
    }

    public readonly struct ConfiguredStream(PooledStream<TRequest, TItem> source, bool capture)
    {
        public ConfiguredStream WithCancellation(CancellationToken token) => new(source.WithCancellation(token), capture);

        public ConfiguredEnumerator GetAsyncEnumerator() => new(source.GetAsyncEnumerator(), capture);

        public readonly struct ConfiguredEnumerator(Enumerator cursor, bool capture)
        {
            public TItem Current => cursor.Current;
            public ConfiguredValueTaskAwaitable<bool> MoveNextAsync() => cursor.MoveNextAsync().ConfigureAwait(capture);
            public ConfiguredValueTaskAwaitable DisposeAsync() => cursor.DisposeAsync().ConfigureAwait(capture);
        }
    }
}
