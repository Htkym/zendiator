using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.Stream.Tests;

public sealed record Range(int Count, bool Suspend) : IStreamRequest<int>
{
    public int Produced, Closed;
    public int YieldAt = -1;
}

[Handler]
public sealed class Numbers : IStreamHandler<Range, int>
{
    public async IAsyncEnumerable<int> Handle(Range request, [EnumeratorCancellation] CancellationToken token)
    {
        var count = request.Count;
        try
        {
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (request.Suspend || i == request.YieldAt)
                    await Task.Yield();
                request.Produced++;
                yield return i;
            }
        }
        finally
        {
            request.Closed++;
        }
    }
}

public sealed record Offset(int Count) : IStreamRequest<int>;

[Handler]
public sealed class StatefulNumbers : IStreamHandler<Offset, int>
{
    private int _last;

    public async IAsyncEnumerable<int> Handle(Offset request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return ++_last;
        }
    }
}

public sealed record AmbientRange(AsyncLocal<int> Value) : IStreamRequest<int>
{
    public SynchronizationContext? Context;
    public TaskScheduler? Scheduler;
}

[Handler]
public sealed class AmbientNumbers : IStreamHandler<AmbientRange, int>
{
    public async IAsyncEnumerable<int> Handle(AmbientRange request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < 2; i++)
        {
            token.ThrowIfCancellationRequested();
            request.Value.Value += 10 + i;
            await Task.Yield();
            request.Context = SynchronizationContext.Current;
            request.Scheduler = TaskScheduler.Current;
            yield return request.Value.Value;
        }
    }
}

[UseMiddleware<SelectOdd>]
public sealed record FilteredRange(int Count) : IStreamRequest<int>;

[Handler]
public sealed class FilteredNumbers : IStreamHandler<FilteredRange, int>
{
    public async IAsyncEnumerable<int> Handle(FilteredRange request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}

[Middleware]
public sealed class SelectOdd
{
    public bool Accept(FilteredRange request, int item) => item % 2 == 1;
    public int Map(FilteredRange request, int item) => 2 * item;
}

public sealed record OwnedRange(bool Suspend, int FailAt = -1) : IStreamRequest<int>
{
    public List<string> Cleanup { get; } = [];
    public Resource Open(string name) => new(this, name);
    public sealed class Resource(OwnedRange request, string name) : IDisposable, IAsyncDisposable
    {
        public Resource OpenItem(int index) => index == request.FailAt ? throw new FormatException() : request.Open($"item {index}");

        public void Dispose() => request.Cleanup.Add(name);

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            request.Cleanup.Add("async " + name);
        }
    }
}

[Handler(RequirePooledStream = true)]
public sealed class OwnedNumbers : IStreamHandler<OwnedRange, int>
{
    public async IAsyncEnumerable<int> Handle(OwnedRange request, [EnumeratorCancellation] CancellationToken token)
    {
        using var owner = request.Open("owner");
        try
        {
            await using var batch = request.Open("batch");
            var i = 0;
            while (i < 5)
            {
                token.ThrowIfCancellationRequested();
                using var item = batch.OpenItem(i);
                if (request.Suspend)
                    await Task.Yield();
                if (i == 2)
                    yield break;
                yield return i;
                ++i;
            }
        }
        finally
        {
            request.Cleanup.Add("finally");
        }
    }
}

[UseMiddleware<AmbientFilter>]
public sealed record FilterInput(AsyncLocal<int> Ambient, CancellationTokenSource Cancel, bool Suspend) : IStreamRequest<int>
{
    public int Read;

    [Handler(RequirePooledStream = true)]
    public static async IAsyncEnumerable<int> Items(FilterInput request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < 10; i++)
        {
            if (request.Suspend)
                await Task.Yield();
            request.Read++;
            yield return i;
        }
    }
}

[Middleware]
public sealed class AmbientFilter
{
    public static bool Accept(FilterInput request, int item)
    {
        request.Ambient.Value++;
        if (item == 3)
            request.Cancel.Cancel();
        return item < 2;
    }
}

public sealed class GeneratedStreamTests
{
    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddZendiator();
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Middleware]
    public sealed class AppendDigit
    {
        public int Digit = 1;
        public int Scale = 1;
        public int Map(Range request, int item) => 10 * item + Digit / Scale;
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(true, -1)]
    [InlineData(false, 15)]
    public async Task Repeated_maps_keep_their_resolved_instances_across_a_late_yield_and_failure(bool transient, int yieldBeforeFailure)
    {
        var services = new ServiceCollection();
        var count = 0;
        var last = new AppendDigit();
        if (transient)
            services.AddTransient(_ => last = new AppendDigit { Digit = ++count });
        else
            services.AddScoped(_ => last);
        services.AddZendiator<AppendDigit>(c =>
        {
            c.AddHandler<Numbers>();
            c.UseMiddleware<AppendDigit>();
            c.UseMiddleware<AppendDigit>();
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.AppendDigit.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        var request = new Range(24, false) { YieldAt = 17 };
        await using (var cursor = mediator.StreamAsync(request, token).GetAsyncEnumerator(token))
        {
            for (var i = 0; i < 20; i++)
            {
                Assert.True(await cursor.MoveNextAsync());
                Assert.Equal(i * 100 + (transient ? 21 : 11), cursor.Current);
            }
        }
        Assert.Equal(1, request.Closed);
        request.YieldAt = yieldBeforeFailure;
        await using var failing = mediator.StreamAsync(request, token).GetAsyncEnumerator(token);
        for (var i = 0; i < 16; i++)
            Assert.True(await failing.MoveNextAsync());
        last.Scale = 0;
        await Assert.ThrowsAsync<DivideByZeroException>(async () => await failing.MoveNextAsync());
        Assert.Throws<InvalidOperationException>(() => failing.Current);
        Assert.False(await failing.MoveNextAsync());
        Assert.Equal(2, request.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pooled_iterator_clears_locals_and_runs_finally_after_completion_and_early_stop(bool stop)
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        using var api = new CancellationTokenSource();
        using var enumeration = new CancellationTokenSource();
        var request = new Range(32, false);
        var expected = stop ? 1 : request.Count;
        Assert.Equal(expected, await Read(mediator, request, api.Token, enumeration.Token, stop));
        var start = GC.GetAllocatedBytesForCurrentThread();
        var count = 0;
        for (var i = 0; i < 256; i++)
            count += await Read(mediator, request, api.Token, enumeration.Token, stop);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, allocated);
        Assert.Equal(256 * expected, count);
        Assert.Equal(257 * expected, request.Produced);
        Assert.Equal(257, request.Closed);

        var suspended = new Range(9, true);
        Assert.Equal(stop ? 1 : 9, await Read(mediator, suspended, api.Token, enumeration.Token, stop));
        Assert.Equal((stop ? 1 : 9, 1), (suspended.Produced, suspended.Closed));
        Assert.Equal(257, request.Closed);
    }

    private static async ValueTask<int> Read(IZendiator mediator, Range request,
        CancellationToken api, CancellationToken enumeration, bool stop)
    {
        var count = 0;
        await foreach (var value in mediator.StreamAsync(request, api).WithCancellation(enumeration))
        {
            if (value != count++)
                throw new InvalidOperationException("Items were skipped or duplicated.");
            if (stop)
                break;
        }
        return count;
    }

    [Fact]
    public async Task Yield_carries_the_producer_context_without_overwriting_the_caller()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var ambient = new AsyncLocal<int>();
        foreach (var tenant in new[] { 42, 99 })
        {
            ambient.Value = tenant;
            var values = new List<int>();
            await foreach (var value in mediator.StreamAsync(new AmbientRange(ambient), token))
            {
                Assert.Equal(tenant, ambient.Value);
                values.Add(value);
            }
            Assert.Equal([tenant + 10, tenant + 11], values);
        }
    }

    [Fact]
    public async Task Producer_yield_posts_to_the_current_synchronization_context()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var request = new AmbientRange(new AsyncLocal<int> { Value = 1 });
        await using var cursor = mediator.StreamAsync(request, token).GetAsyncEnumerator(token);
        var context = new ManualContext();
        var previous = SynchronizationContext.Current;
        ValueTask<bool> move;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            move = cursor.MoveNextAsync();
            Assert.False(move.IsCompleted);
            context.Resume();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        Assert.True(await move);
        Assert.Same(context, request.Context);
        Assert.Equal(11, cursor.Current);
        Assert.Equal(1, request.Value.Value);
    }

    private sealed class ManualContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Run, object? State)> _pending = new();

        public override void Post(SendOrPostCallback d, object? state) => _pending.Enqueue((d, state));

        internal void Resume()
        {
            var (run, state) = _pending.Dequeue();
            run(state);
        }
    }

    [Fact]
    public async Task Producer_yield_uses_the_current_task_scheduler_without_a_synchronization_context()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var pair = new ConcurrentExclusiveSchedulerPair();
        var request = new AmbientRange(new AsyncLocal<int> { Value = 3 });
        try
        {
            await Task.Factory.StartNew(async () =>
            {
                await using var cursor = mediator.StreamAsync(request, token).GetAsyncEnumerator(token);
                Assert.True(await cursor.MoveNextAsync());
                Assert.Equal(13, cursor.Current);
            }, token, TaskCreationOptions.None, pair.ExclusiveScheduler).Unwrap();
            Assert.Same(pair.ExclusiveScheduler, request.Scheduler);
            Assert.Equal(3, request.Value.Value);
        }
        finally
        {
            pair.Complete();
            await pair.Completion;
        }
    }

    private sealed class CancelAfterOne(CancellationTokenSource source) : IStreamSink<int>
    {
        public ValueTask<bool> OnNextAsync(int item, CancellationToken cancellationToken)
        {
            source.Cancel();
            return new(true);
        }
    }

    [Fact]
    public async Task Cancellation_after_the_last_item_takes_precedence_over_synchronous_exhaustion()
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        using var source = new CancellationTokenSource();
        var request = new Range(16, false);
        await using var cursor = mediator.StreamAsync(request, source.Token).GetAsyncEnumerator(source.Token);
        for (var i = 0; i < request.Count; ++i)
            Assert.True(await cursor.MoveNextAsync());
        source.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cursor.MoveNextAsync());
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal((request.Count, 1), (request.Produced, request.Closed));
    }

    [Fact]
    public async Task Cancellation_after_a_synchronous_sink_closes_before_the_next_item()
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        using var source = new CancellationTokenSource();
        var request = new Range(3, false);
        var stream = mediator.StreamAsync(request, source.Token);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.ConsumeAsync(new CancelAfterOne(source)));
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal((1, 1), (request.Produced, request.Closed));
    }

    private sealed class StopAfterTwo(List<int> values) : IStreamSink<int>
    {
        public async ValueTask<bool> OnNextAsync(int item, CancellationToken cancellationToken)
        {
            await Task.Yield();
            values.Add(item);
            return values.Count < 2;
        }
    }

    [Fact]
    public async Task A_suspended_sink_can_stop_a_filtered_stream_and_enumeration_can_restart()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var values = new List<int>();
        var stream = mediator.StreamAsync(new FilteredRange(6), token);
        await stream.ConsumeAsync(new StopAfterTwo(values));
        Assert.Equal([2, 6], values);
        values.Clear();
        await foreach (var value in stream)
            values.Add(value);
        Assert.Equal([2, 6, 10], values);
    }

    [Fact]
    public async Task Iterator_with_instance_state_retains_the_scoped_handler()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var values = new List<int>();
        for (var pass = 0; pass < 2; pass++)
            await foreach (var value in mediator.StreamAsync(new Offset(2), token))
                values.Add(value);
        Assert.Equal([1, 2, 3, 4], values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task While_iterator_unwinds_only_acquired_resources_across_yield_break_failure_and_early_disposal(bool suspend)
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var token = TestContext.Current.CancellationToken;
        var full = new OwnedRange(suspend);
        var items = new List<int>();
        await foreach (var value in mediator.StreamAsync(full, token))
            items.Add(value);
        Assert.Equal([0, 1], items);
        Assert.Equal(["item 0", "item 1", "item 2", "async batch", "finally", "owner"], full.Cleanup);

        var stopped = new OwnedRange(suspend);
        await foreach (var value in mediator.StreamAsync(stopped, token))
        {
            Assert.Equal(0, value);
            Assert.Empty(stopped.Cleanup);
            break;
        }
        Assert.Equal(["item 0", "async batch", "finally", "owner"], stopped.Cleanup);

        var failed = new OwnedRange(suspend, FailAt: 1);
        await using var cursor = mediator.StreamAsync(failed, token).GetAsyncEnumerator(token);
        Assert.True(await cursor.MoveNextAsync());
        await Assert.ThrowsAsync<FormatException>(async () => await cursor.MoveNextAsync());
        Assert.Equal(["item 0", "async batch", "finally", "owner"], failed.Cleanup);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Filtering_isolates_ambient_changes_and_rechecks_cancellation_between_rejected_items(bool suspend)
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        using var cancel = new CancellationTokenSource();
        var input = new FilterInput(new AsyncLocal<int> { Value = 7 }, cancel, suspend);
        await using var cursor = mediator.StreamAsync(input, cancel.Token).GetAsyncEnumerator(cancel.Token);
        Assert.True(await cursor.MoveNextAsync());
        Assert.True(await cursor.MoveNextAsync());
        Assert.Equal(7, input.Ambient.Value);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cursor.MoveNextAsync());
        Assert.Equal(4, input.Read);
        Assert.Equal(7, input.Ambient.Value);
    }
}
