using Microsoft.Extensions.DependencyInjection;
using Xunit;
using NativeMediator = global::Zendiator.Allocation.Tests.Generated.AllocationStreams.IZendiator;

namespace Zendiator.Allocation.Tests;

public sealed class AllocationTests
{
    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddZendiator();
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static async ValueTask<long> Measure(Func<ValueTask> action)
    {
        await action();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1024; i++)
            await action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public async Task Warm_sync_multi_span_does_not_allocate_a_result_container()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var sum = 0;
        var allocated = await Measure(() =>
        {
            Span<int> results = stackalloc int[2];
            if (mediator.SendAll(new SyncMulti(10), results, token) != results.Length)
                throw new InvalidOperationException("Missing result.");
            sum += results[0] + results[1];
            return default;
        });
        Assert.Equal(0, allocated);
        Assert.Equal(21 * 1025, sum);
    }

    [Fact]
    public async Task Zero_behavior_sync_dispatch_allocates_nothing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var sum = 0;
        var allocated = await Measure(async () => sum += await mediator.SendAsync(new Direct(41), token));
        Assert.Equal(0, allocated);
        Assert.Equal(41 * 1025, sum);
    }

    [Fact]
    public async Task Single_passthrough_behavior_sync_dispatch_allocates_nothing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var sum = 0;
        var allocated = await Measure(async () => sum += await mediator.SendAsync(new Ping(7), token));
        Assert.Equal(0, allocated);
        Assert.Equal(7 * 1025, sum);
    }

    [Fact]
    public async Task Native_stream_completion_allocates_nothing()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddZendiator<AllocationStreams>(configuration => configuration.AddHandler<AllocStreamHandler>());
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<NativeMediator>();
        var request = new AllocStream(16);
        var sink = new SumSink();
        var allocated = await Measure(() => mediator.StreamSource(request, token).ConsumeAsync(sink));
        Assert.Equal(0, allocated);
        Assert.Equal(120 * 1025, sink.Sum);
        Assert.Equal(16 * 1025, sink.Calls);
    }

    private sealed class SumSink : IStreamSink<int>
    {
        public int Sum, Calls;
        public ValueTask<bool> OnNextAsync(int item, CancellationToken cancellationToken)
        {
            if (item != Calls++ % 16)
                throw new InvalidOperationException("The mutable cursor lost its iteration state.");
            Sum += item;
            return new(true);
        }
    }
}

[ZendiatorComposition("AllocationStreams")]
public sealed class AllocationStreams;
