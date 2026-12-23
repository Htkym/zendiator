using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Zendiator.CachePolicy.Tests;

public sealed class ScaleAndAllocationTests
{
    private static void AddCountingFactories(ServiceCollection services, ServiceLifetime lifetime)
    {
        void Add<T>(Func<IServiceProvider, T> factory) where T : class
        {
            var descriptor = ServiceDescriptor.Describe(typeof(T), sp => factory(sp), lifetime);
            services.Add(descriptor);
        }

        Add<Val0Handler>(sp =>
        {
            Interlocked.Increment(ref Val0Handler.FactoryCalls);
            return new Val0Handler();
        });
        Add<Guid0Handler>(sp =>
        {
            Interlocked.Increment(ref Guid0Handler.FactoryCalls);
            return new Guid0Handler();
        });
        Add<ProbeHandler>(sp =>
        {
            Interlocked.Increment(ref ProbeHandler.FactoryCalls);
            return new ProbeHandler();
        });
        Add<PipeHandler>(sp =>
        {
            Interlocked.Increment(ref PipeHandler.FactoryCalls);
            return new PipeHandler();
        });
        Add<PipeB0>(sp =>
        {
            Interlocked.Increment(ref PipeB0.FactoryCalls);
            return new PipeB0();
        });
        Add<PipeB1>(sp =>
        {
            Interlocked.Increment(ref PipeB1.FactoryCalls);
            return new PipeB1();
        });
        Add<PipeB2>(sp =>
        {
            Interlocked.Increment(ref PipeB2.FactoryCalls);
            return new PipeB2();
        });
        Add<GateHandler>(sp =>
        {
            Interlocked.Increment(ref GateHandler.FactoryCalls);
            return new GateHandler();
        });
        Add<RetryHandler>(sp =>
        {
            Interlocked.Increment(ref RetryHandler.FactoryCalls);
            return new RetryHandler();
        });
        Add<TokHandler>(sp =>
        {
            Interlocked.Increment(ref TokHandler.FactoryCalls);
            return new TokHandler();
        });
        Add<AddHandler>(sp =>
        {
            Interlocked.Increment(ref AddHandler.FactoryCalls);
            return new AddHandler();
        });
        Add<RefHandler>(sp =>
        {
            Interlocked.Increment(ref RefHandler.FactoryCalls);
            return new RefHandler();
        });
        Add<ExpHandler>(sp =>
        {
            Interlocked.Increment(ref ExpHandler.FactoryCalls);
            return new ExpHandler();
        });
        Add<ExpPipeHandler>(sp =>
        {
            Interlocked.Increment(ref ExpPipeHandler.FactoryCalls);
            return new ExpPipeHandler();
        });
        Add<SuspHandler>(sp =>
        {
            Interlocked.Increment(ref SuspHandler.FactoryCalls);
            return new SuspHandler();
        });
        Add<SuspPipeHandler>(sp =>
        {
            Interlocked.Increment(ref SuspPipeHandler.FactoryCalls);
            return new SuspPipeHandler();
        });
        Add<FailHandler>(sp =>
        {
            Interlocked.Increment(ref FailHandler.FactoryCalls);
            return new FailHandler();
        });
        Add<DispHandler>(sp =>
        {
            Interlocked.Increment(ref DispHandler.FactoryCalls);
            return new DispHandler();
        });
        Add<ReHandler>(sp =>
        {
            Interlocked.Increment(ref ReHandler.FactoryCalls);
            return new ReHandler();
        });
    }

    [Fact]
    public async Task Unused_routes_are_never_constructed()
    {
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        AddCountingFactories(services, ServiceLifetime.Scoped);
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        for (var i = 0; i < 3; i++)
            Assert.Equal(42, await mediator.SendAsync(new Val0(41), TestContext.Current.CancellationToken));
        Assert.Equal(1, Val0Handler.FactoryCalls);
        Assert.Equal(0, Guid0Handler.FactoryCalls);
        Assert.Equal(0, ProbeHandler.FactoryCalls);
        Assert.Equal(0, PipeHandler.FactoryCalls);
        Assert.Equal(0, PipeB0.FactoryCalls);
        Assert.Equal(0, PipeB1.FactoryCalls);
        Assert.Equal(0, PipeB2.FactoryCalls);
        Assert.Equal(0, GateHandler.FactoryCalls);
        Assert.Equal(0, RetryHandler.FactoryCalls);
        Assert.Equal(0, TokHandler.FactoryCalls);
        Assert.Equal(0, AddHandler.FactoryCalls);
        Assert.Equal(0, RefHandler.FactoryCalls);
        Assert.Equal(0, ExpHandler.FactoryCalls);
        Assert.Equal(0, ExpPipeHandler.FactoryCalls);
        Assert.Equal(0, SuspHandler.FactoryCalls);
        Assert.Equal(0, SuspPipeHandler.FactoryCalls);
        Assert.Equal(0, FailHandler.FactoryCalls);
        Assert.Equal(0, DispHandler.FactoryCalls);
        Assert.Equal(0, ReHandler.FactoryCalls);
        Assert.Equal(0, PipeB0.HandleCalls);
    }

    private static long Measure(Action action)
    {
        for (var i = 0; i < 32; i++)
            action();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1024; i++)
            action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void Stateless_scope_and_dispatch_cost_no_more_than_an_empty_DI_scope()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddZendiator<Stateless>(c => c.AddHandler<StatelessHandler>());
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var empty = Measure(() =>
        {
            using var scope = provider.CreateAsyncScope();
        });
        var sum = 0;
        var actual = Measure(() =>
        {
            using var scope = provider.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<Generated.Stateless.IZendiator>();
            sum += mediator.Send(new StatelessRequest(7), token);
        });
        Assert.Equal(7 * (1024 + 32), sum);
        Assert.Equal(empty, actual);
    }

    [Fact]
    public async Task Warm_paths_allocate_nothing()
    {
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        services.AddZendiator();
        var token = TestContext.Current.CancellationToken;
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(42, await mediator.SendAsync(new Val0(41), token));
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
        var sum = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1024; i++)
        {
            sum += await mediator.SendAsync(new Val0(41), token);
            sum += await mediator.SendAsync(new PipeReq(1), token);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal((42 + 1001) * 1024, sum);
        Assert.Equal(0, allocated);
    }
}

[ZendiatorComposition]
public sealed class Stateless;

public readonly record struct StatelessRequest(int Value) : ISyncRequest<int>;

[Handler]
public sealed class StatelessHandler : ISyncRequestHandler<StatelessRequest, int>
{
    public int Handle(StatelessRequest request, CancellationToken cancellationToken) => request.Value;
}
