using Xunit;
using Zendiator.Streaming;

namespace Zendiator.Stream.Tests;

public sealed class CursorTests
{
    [Fact]
    public async Task Cold_disposal_and_old_copies_cannot_acquire_or_close_another_enumeration()
    {
        var probe = new Probe();
        var token = TestContext.Current.CancellationToken;
        var stream = probe.Read(token);
        var cold = stream.GetAsyncEnumerator(token);
        await cold.DisposeAsync();
        Assert.Equal((0, 0), (probe.Opens, probe.Closes));

        var old = stream.GetAsyncEnumerator(token);
        Assert.True(await old.MoveNextAsync());
        await old.DisposeAsync();
        var active = stream.GetAsyncEnumerator(token);
        Assert.True(await active.MoveNextAsync());
        Assert.False(await old.MoveNextAsync());
        Assert.Throws<InvalidOperationException>(() => old.Current);
        await old.DisposeAsync();
        Assert.Equal(1, active.Current);
        Assert.Equal((2, 1), (probe.Opens, probe.Closes));

        var other = stream.GetAsyncEnumerator(token);
        Assert.True(await other.MoveNextAsync());
        Assert.True(await active.MoveNextAsync());
        Assert.Equal((1, 2), (other.Current, active.Current));
        Assert.False(await active.MoveNextAsync());
        Assert.Equal(2, probe.Closes);
        await active.DisposeAsync();
        await other.DisposeAsync();
        Assert.Equal(3, probe.Closes);
    }

    [Fact]
    public async Task Move_is_exclusive_until_consumed_and_pending_disposers_share_one_cleanup()
    {
        var probe = new Probe { ReadGate = new(), DisposeGate = new() };
        var token = TestContext.Current.CancellationToken;
        var cursor = probe.Read(token).GetAsyncEnumerator(token);
        var first = cursor.MoveNextAsync();
        Assert.False(first.IsCompleted);
        Assert.Throws<InvalidOperationException>(() => cursor.Current);
        Assert.Throws<InvalidOperationException>(() => { _ = cursor.MoveNextAsync(); });
        Assert.Throws<InvalidOperationException>(() => { _ = cursor.DisposeAsync(); });
        probe.ReadGate.SetResult(true);
        Assert.Throws<InvalidOperationException>(() => { _ = cursor.DisposeAsync(); });
        Assert.True(await first);
        Assert.Equal(1, cursor.Current);

        var disposal = cursor.DisposeAsync().AsTask();
        var joining = cursor.DisposeAsync().AsTask();
        Assert.False(disposal.IsCompleted);
        Assert.False(joining.IsCompleted);
        Assert.Throws<InvalidOperationException>(() => { _ = cursor.MoveNextAsync(); });
        var failure = new ArithmeticException();
        probe.DisposeGate.SetException(failure);
        Assert.Same(failure, await Assert.ThrowsAsync<ArithmeticException>(() => disposal));
        Assert.Same(failure, await Assert.ThrowsAsync<ArithmeticException>(() => joining));
        Assert.Equal(1, probe.Closes);
        await cursor.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Either_input_can_interrupt_a_suspended_producer_and_the_next_lease_is_independent(bool cancelApi)
    {
        using var api = new CancellationTokenSource();
        using var enumeration = new CancellationTokenSource();
        var probe = new Probe { ReadGate = new() };
        var cursor = probe.Read(api.Token).GetAsyncEnumerator(enumeration.Token);
        var move = cursor.MoveNextAsync();
        Assert.False(move.IsCompleted);
        await (cancelApi ? api : enumeration).CancelAsync();
        var cancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await move);
        Assert.Equal(probe.Token, cancellation.CancellationToken);
        Assert.Same(cancellation, probe.Error);
        Assert.Equal(1, probe.Closes);
        await cursor.DisposeAsync();
        probe.ReadGate = null;
        var token = TestContext.Current.CancellationToken;
        var next = probe.Read(token).GetAsyncEnumerator(token);
        Assert.True(await next.MoveNextAsync());
        await next.DisposeAsync();
        Assert.Equal(2, probe.Closes);
    }

    [Fact]
    public async Task Cancellation_before_open_skips_acquisition_and_cleanup()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var probe = new Probe();
        var cursor = probe.Read(canceled.Token).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cursor.MoveNextAsync());
        await cursor.DisposeAsync();
        Assert.Equal((0, 0), (probe.Opens, probe.Closes));
    }

    [Fact]
    public async Task Failed_open_closes_once_and_cleanup_error_takes_precedence()
    {
        var probe = new Probe { OpenGate = new(), DisposeGate = new() };
        var token = TestContext.Current.CancellationToken;
        var cursor = probe.Read(token).GetAsyncEnumerator(token);
        var move = cursor.MoveNextAsync();
        Assert.False(move.IsCompleted);
        var failure = new FormatException();
        var cleanup = new ArithmeticException();
        probe.OpenGate.SetException(failure);
        probe.DisposeGate.SetException(cleanup);
        Assert.Same(cleanup, await Assert.ThrowsAsync<ArithmeticException>(async () => await move));
        Assert.Same(failure, probe.Error);
        Assert.False(await cursor.MoveNextAsync());
        await cursor.DisposeAsync();
        Assert.Equal(1, probe.Closes);
    }

    [Fact]
    public async Task Configured_early_break_and_sink_stop_release_the_producer_once()
    {
        var probe = new Probe();
        var token = TestContext.Current.CancellationToken;
        await foreach (var item in probe.Read(token).WithCancellation(token).ConfigureAwait(false))
        {
            Assert.Equal(1, item);
            break;
        }
        Assert.Equal((1, 1), (probe.Reads, probe.Closes));
        await probe.Read(token).ConsumeAsync(probe);
        Assert.Equal((2, 2), (probe.Reads, probe.Closes));
        Assert.Equal(1, probe.First);
    }

    private sealed class Probe : IStreamSink<int>
    {
        public TaskCompletionSource? OpenGate, DisposeGate;
        public TaskCompletionSource<bool>? ReadGate;
        public int Opens, Reads, Closes, First;
        public CancellationToken Token;
        public Exception? Error;

        public PooledStream<Probe, int> Read(CancellationToken token = default) =>
            new(this, this, token, static () => Cursor.Rent());

        public ValueTask<bool> OnNextAsync(int item, CancellationToken cancellationToken)
        {
            First = item;
            return new(false);
        }
    }

    private sealed class Cursor : PooledStreamCursor<Probe, int, Cursor>
    {
        private int _index;

        protected override int CurrentCore => _index;

        protected override ValueTask OpenAsync()
        {
            Request.Opens++;
            Request.Token = Token;
            return Request.OpenGate is null ? default : new(Request.OpenGate.Task);
        }

        protected override ValueTask<bool> MoveNextCoreAsync()
        {
            Request.Reads++;
            _index++;
            return Request.ReadGate is null ? new(_index <= 2) : new(Request.ReadGate.Task.WaitAsync(Token));
        }

        protected override ValueTask CloseAsync(Exception? error)
        {
            Request.Error = error;
            Request.Closes++;
            return Request.DisposeGate is null ? default : new(Request.DisposeGate.Task);
        }

        protected override void Clear() => _index = 0;
    }
}
