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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Synchronous_enumeration_can_change_threads_or_be_disposed_by_a_copy(bool dispose)
    {
        var probe = new Probe { Count = 18 };
        var token = TestContext.Current.CancellationToken;
        var stream = probe.Read(token);
        var owner = stream.GetAsyncEnumerator(token);
        var copy = owner;
        for (var i = 1; i <= 16; i++)
        {
            Assert.True(await owner.MoveNextAsync());
            Assert.Equal(i, owner.Current);
        }

        await Task.Factory.StartNew(async () =>
        {
            if (dispose)
                await copy.DisposeAsync();
            else
            {
                Assert.True(await copy.MoveNextAsync());
                Assert.Equal(17, copy.Current);
            }
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

        if (!dispose)
        {
            Assert.True(await owner.MoveNextAsync());
            Assert.Equal(18, owner.Current);
            await owner.DisposeAsync();
        }
        Assert.Equal(1, probe.Closes);
        var next = stream.GetAsyncEnumerator(token);
        Assert.True(await next.MoveNextAsync());
        Assert.False(await copy.MoveNextAsync());
        await copy.DisposeAsync();
        Assert.Equal(1, next.Current);
        await next.DisposeAsync();
        Assert.Equal(2, probe.Closes);
    }

    [Fact]
    public async Task A_late_suspension_excludes_copies_until_the_result_has_been_consumed()
    {
        var probe = new Probe { Count = 18 };
        var token = TestContext.Current.CancellationToken;
        var stream = new PooledStream<Probe, int>(probe, probe, token, static () => new Cursor());
        await using var owner = stream.GetAsyncEnumerator(token);
        for (var i = 0; i < 16; i++)
            Assert.True(await owner.MoveNextAsync());
        using var entered = new ManualResetEventSlim();
        using var observed = new ManualResetEventSlim();
        probe.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.OnRead = () =>
        {
            entered.Set();
            observed.Wait(token);
        };
        var competing = Task.Factory.StartNew(() =>
        {
            entered.Wait(token);
            try
            {
                Assert.Throws<InvalidOperationException>(() => owner.Current);
                Assert.Throws<InvalidOperationException>(() => { _ = owner.MoveNextAsync(); });
                Assert.Throws<InvalidOperationException>(() => { _ = owner.DisposeAsync(); });
            }
            finally
            {
                observed.Set();
            }
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var pending = owner.MoveNextAsync();
        Assert.False(pending.IsCompleted);
        await competing;
        Assert.Throws<InvalidOperationException>(() => { _ = owner.DisposeAsync(); });
        probe.OnRead = null;
        probe.ReadGate.SetResult(true);
        Assert.True(await pending);
        Assert.Equal(17, owner.Current);
        probe.ReadGate = null;
        Assert.True(await owner.MoveNextAsync());
        Assert.Equal(18, owner.Current);
        Assert.False(await owner.MoveNextAsync());
        Assert.Equal(1, probe.Closes);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Configured_moves_and_disposal_honor_the_capture_setting(bool capture)
    {
        var token = TestContext.Current.CancellationToken;
        var probe = new Probe { ReadGate = new(), DisposeGate = new() };
        var context = new CountingContext();
        var cursor = probe.Read(token).ConfigureAwait(capture).GetAsyncEnumerator();
        var move = Start(Move);
        Assert.False(move.IsCompleted);
        probe.ReadGate.SetResult(true);
        await move.WaitAsync(token);
        Assert.Equal(1, cursor.Current);
        Assert.Equal(capture ? 1 : 0, context.Posts);

        var close = Start(Dispose);
        Assert.False(close.IsCompleted);
        probe.DisposeGate.SetResult();
        await close.WaitAsync(token);
        Assert.Equal(capture ? 2 : 0, context.Posts);
        Assert.Equal(1, probe.Closes);

        async Task Move() => Assert.True(await cursor.MoveNextAsync());
        async Task Dispose() => await cursor.DisposeAsync();

        Task Start(Func<Task> operation)
        {
            var previous = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(context);
                return operation();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }
    }

    private sealed class CountingContext : SynchronizationContext
    {
        public int Posts;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref Posts);
            base.Post(d, state);
        }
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
        public Action? OnRead;
        public int Count = 2, Opens, Reads, Closes, First;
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
        protected override bool IsolatesExecutionContext => false;

        protected override ValueTask OpenAsync()
        {
            Request.Opens++;
            Request.Token = Token;
            return Request.OpenGate is null ? default : new(Request.OpenGate.Task);
        }

        protected override ValueTask<bool> MoveNextCoreAsync()
        {
            Request.OnRead?.Invoke();
            Request.Reads++;
            _index++;
            return Request.ReadGate is null ? new(_index <= Request.Count) : new(Request.ReadGate.Task.WaitAsync(Token));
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
