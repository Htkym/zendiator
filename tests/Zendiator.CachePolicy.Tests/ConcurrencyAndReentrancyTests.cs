using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.CachePolicy.Tests;

public sealed class ConcurrencyAndReentrancyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inline_activation_shares_a_scoped_instance_with_direct_resolution(bool directFirst)
    {
        var services = new ServiceCollection();
        services.AddZendiator<ConcurrencyAndReentrancyTests>(c => c.AddHandler<Guid0Handler>());
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var direct = directFirst ? sp.GetRequiredService<Guid0Handler>() : null;
        var mediator = sp.GetRequiredService<Generated.ConcurrencyAndReentrancyTests.IZendiator>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            await start.Task;
            return await mediator.SendAsync(new Guid0(), TestContext.Current.CancellationToken);
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(tasks);
        direct ??= sp.GetRequiredService<Guid0Handler>();
        Assert.All(results, value => Assert.Equal(direct.Id, value));
    }

    [Fact]
    public async Task External_monitor_on_mediator_does_not_block_dispatch()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddZendiator();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var monitorOwner = Task.Factory.StartNew(() =>
        {
            lock (mediator)
            {
                entered.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(30), token))
                    throw new TimeoutException("Dispatch used a lock on the mediator.");
            }
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        try
        {
            Assert.Equal(42, await mediator.SendAsync(new Val0(41), token));
        }
        finally
        {
            release.Set();
            await monitorOwner;
        }
    }

    [Fact]
    public async Task Concurrent_sends_resolve_each_transient_independently()
    {
        var token = TestContext.Current.CancellationToken;
        var calls = 0;
        var services = new ServiceCollection();
        services.AddTransient(_ => new ProbeHandler { Marker = Interlocked.Increment(ref calls) });
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task;
            return await mediator.SendAsync(new ProbeReq(), token);
        }).ToArray();
        start.SetResult();
        Assert.Equal(Enumerable.Range(1, 8), (await Task.WhenAll(workers)).Order());
        Assert.Equal(8, calls);
    }

    [Fact]
    public async Task Repeated_contended_first_use_publishes_a_scoped_handler_and_middleware_once()
    {
        const int Rounds = 16;
        var token = TestContext.Current.CancellationToken;
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            Interlocked.Increment(ref PipeB0.FactoryCalls);
            return new PipeB0();
        });
        services.AddScoped(_ =>
        {
            Interlocked.Increment(ref Val0Handler.FactoryCalls);
            return new Val0Handler();
        });
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        using var barrier = new Barrier(4);
        var scopes = Enumerable.Range(0, Rounds).Select(_ => provider.CreateAsyncScope()).ToArray();
        try
        {
            var mediators = scopes.Select(scope => scope.ServiceProvider.GetRequiredService<IZendiator>()).ToArray();
            var workers = Enumerable.Range(0, 4).Select(worker => Task.Factory.StartNew(async () =>
            {
                foreach (var mediator in mediators)
                {
                    if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10), token))
                        throw new TimeoutException("Dispatch did not complete.");
                    if (worker < 2)
                        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), token));
                    else
                        Assert.Equal(42, await mediator.SendAsync(new Val0(41), token));
                }
            }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();
            await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(60), token);
            Assert.Equal(Rounds, PipeB0.FactoryCalls);
            Assert.Equal(Rounds, PipeB0.Constructions);
            Assert.Equal(Rounds, PipeHandler.Constructions);
            Assert.Equal(Rounds, Val0Handler.FactoryCalls);
            Assert.Equal(Rounds, Val0Handler.Constructions);
        }
        finally
        {
            foreach (var scope in scopes)
                await scope.DisposeAsync();
        }
    }

    [Fact]
    public async Task Independent_scopes_can_initialize_a_handler_at_the_same_time()
    {
        var token = TestContext.Current.CancellationToken;
        using var both = new Barrier(2);
        var services = new ServiceCollection();
        services.AddScoped(_ =>
        {
            if (!both.SignalAndWait(TimeSpan.FromSeconds(10), token))
                throw new TimeoutException("One scope blocked another.");
            return new Guid0Handler();
        });
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        Task<Guid> Invoke(IServiceScope scope) => Task.Factory.StartNew(async () =>
            await scope.ServiceProvider.GetRequiredService<IZendiator>().SendAsync(new Guid0(), token),
            token, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

        var values = await Task.WhenAll(Invoke(first), Invoke(second));
        Assert.NotEqual(values[0], values[1]);
    }

    [Fact]
    public async Task Middleware_reentrant_sends_stay_independent()
    {
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        for (var i = 0; i < 3; i++)
            Assert.Equal(1007, await mediator.SendAsync(new ReReq(5), TestContext.Current.CancellationToken));
        Assert.Equal(3, ReenterBehavior.HandleCalls);
    }
}
