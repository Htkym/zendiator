using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.CachePolicy.Tests;

public sealed class RouteDependencySetTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Direct_resolution_and_dispatch_share_the_scoped_middleware(bool directFirst)
    {
        var token = TestContext.Current.CancellationToken;
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var mediator = sp.GetRequiredService<IZendiator>();
        var direct = directFirst ? sp.GetRequiredService<PipeB1>() : null;
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
        direct ??= sp.GetRequiredService<PipeB1>();
        Assert.Same(direct, sp.GetRequiredService<PipeB1>());
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
        Assert.Equal(1, PipeB1.Constructions);
        Assert.Equal(1, PipeHandler.Constructions);
        Assert.Equal(2, PipeB1.HandleCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Waiters_retry_after_a_failed_scoped_activation(int failingStage)
    {
        var token = TestContext.Current.CancellationToken;
        TestCounters.ResetAll();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var services = new ServiceCollection();
        var calls = 0;
        T Create<T>() where T : new()
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(30), token))
                    throw new TimeoutException();
                throw new FormatException("activation");
            }
            return new T();
        }

        if (failingStage == 0)
            services.AddScoped(_ => Create<PipeB0>());
        else if (failingStage == 1)
            services.AddScoped(_ => Create<PipeB1>());
        else
            services.AddScoped(_ => Create<PipeHandler>());
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var first = Task.Factory.StartNew(async () => await Assert.ThrowsAsync<FormatException>(
            async () => await mediator.SendAsync(new PipeReq(1), token)), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = 0;
            var waiters = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(async () =>
            {
                if (Interlocked.Increment(ref started) == 8)
                    ready.SetResult();
                return await mediator.SendAsync(new PipeReq(1), token);
            }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            release.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(10), token);
            var results = await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.All(results, result => Assert.Equal(1001, result));
            Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
            Assert.Equal(2, calls);
            Assert.Equal(1, PipeB0.Constructions);
            Assert.Equal(1, PipeB1.Constructions);
            Assert.Equal(1, PipeB2.Constructions);
            Assert.Equal(1, PipeHandler.Constructions);
            Assert.Equal(failingStage == 0 ? 9 : 10, PipeB0.HandleCalls);
        }
        finally
        {
            release.Set();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Middleware_factory_can_enter_another_route_before_dispatch_finishes(bool outer)
    {
        var token = TestContext.Current.CancellationToken;
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        T Create<T>(IServiceProvider sp) where T : new()
        {
            var value = sp.GetRequiredService<IZendiator>().SendAsync(new GateReq(true), token);
            Assert.True(value.IsCompletedSuccessfully);
            Assert.Equal(7, value.Result);
            return new T();
        }

        if (outer)
            services.AddScoped(Create<PipeB0>);
        else
            services.AddScoped(Create<PipeB1>);
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
        Assert.Equal(7, await mediator.SendAsync(new GateReq(true), token));
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
        Assert.Equal(1, PipeB0.Constructions);
        Assert.Equal(1, PipeB1.Constructions);
        Assert.Equal(1, GateHandler.Constructions);
        Assert.Equal(2, GateBehavior.HandleCalls);
        Assert.Equal(2, PipeB0.HandleCalls);
    }

    [Fact]
    public async Task First_middleware_factory_can_resolve_a_later_handler()
    {
        var token = TestContext.Current.CancellationToken;
        TestCounters.ResetAll();
        PipeHandler? early = null;
        var services = new ServiceCollection();
        services.AddScoped(sp =>
        {
            Interlocked.Increment(ref PipeB0.FactoryCalls);
            early = sp.GetRequiredService<PipeHandler>();
            return new PipeB0();
        });
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
        Assert.Same(early, scope.ServiceProvider.GetRequiredService<PipeHandler>());
        Assert.Equal(1, PipeB0.FactoryCalls);
        Assert.Equal(1, PipeHandler.Constructions);
        Assert.Equal(2, PipeB0.HandleCalls);
    }
}
