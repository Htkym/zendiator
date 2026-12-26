using System.Threading.Channels;

namespace Zendiator.PubSub;

internal sealed class PubSubStream<TMessage> : IAsyncEnumerable<TMessage>
{
    private readonly BoundedChannelOptions _buffer;
    private readonly bool _fail;
    private readonly CancellationToken _token;
    private readonly Action<Reader> _subscribe;

    internal PubSubStream(PubSubStreamOptions options, CancellationToken token, Action<Reader> subscribe)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.Capacity);
        _buffer = new BoundedChannelOptions(options.Capacity == 0 ? 64 : options.Capacity)
        {
            SingleReader = true,
            FullMode = options.Overflow switch
            {
                PubSubOverflowPolicy.Wait or PubSubOverflowPolicy.FailSubscriber => BoundedChannelFullMode.Wait,
                PubSubOverflowPolicy.DropOldest => BoundedChannelFullMode.DropOldest,
                PubSubOverflowPolicy.DropWrite => BoundedChannelFullMode.DropWrite,
                _ => throw new ArgumentOutOfRangeException(nameof(options))
            }
        };
        _fail = options.Overflow == PubSubOverflowPolicy.FailSubscriber;
        _token = token;
        _subscribe = subscribe;
    }

    public IAsyncEnumerator<TMessage> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
        new Reader(this, cancellationToken);

    internal sealed class Reader : IAsyncEnumerator<TMessage>
    {
        private readonly Channel<TMessage> _channel;
        private readonly bool _fail;
        private readonly CancellationTokenSource? _linked;
        private readonly CancellationToken _token;
        private readonly CancellationTokenRegistration _cancellation;
        private volatile bool _registered;
        internal PubSubSubscription Subscription;

        internal Reader(PubSubStream<TMessage> stream, CancellationToken token)
        {
            _channel = Channel.CreateBounded<TMessage>(stream._buffer);
            _fail = stream._fail;
            if (!token.CanBeCanceled)
                token = stream._token;
            else if (stream._token.CanBeCanceled && stream._token != token)
            {
                _linked = CancellationTokenSource.CreateLinkedTokenSource(stream._token, token);
                token = _linked.Token;
            }
            _token = token;
            try
            {
                stream._subscribe(this);
                _cancellation = token.UnsafeRegister(static state => ((Reader)state!).Subscription.Dispose(), this);
                _registered = true;
                if (!Subscription.IsActive)
                    _cancellation.Unregister();
            }
            catch
            {
                Subscription.Dispose();
                _linked?.Dispose();
                throw;
            }
        }

        internal ValueTask WriteAsync(TMessage message, CancellationToken token)
        {
            if (_channel.Writer.TryWrite(message))
                return default;
            if (!_fail)
                return WaitAsync(message, token);
            if (_channel.Writer.TryComplete(new PubSubOverflowException()))
                Subscription.Dispose();
            return default;
        }

        private async ValueTask WaitAsync(TMessage message, CancellationToken token)
        {
            try
            {
                await _channel.Writer.WriteAsync(message, token).ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
            }
        }

        internal void Complete()
        {
            if (_registered)
                _cancellation.Unregister();
            _channel.Writer.TryComplete();
        }

        public TMessage Current { get; private set; } = default!;

        public async ValueTask<bool> MoveNextAsync()
        {
            _token.ThrowIfCancellationRequested();
            while (await _channel.Reader.WaitToReadAsync(_token).ConfigureAwait(false))
            {
                if (_channel.Reader.TryRead(out var item))
                {
                    Current = item;
                    return true;
                }
            }
            _token.ThrowIfCancellationRequested();
            return false;
        }

        public ValueTask DisposeAsync()
        {
            Subscription.Dispose();
            _cancellation.Dispose();
            _linked?.Dispose();
            Current = default!;
            return default;
        }
    }
}
