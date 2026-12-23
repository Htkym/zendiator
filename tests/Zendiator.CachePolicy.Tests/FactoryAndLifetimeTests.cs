using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Zendiator.CachePolicy.Tests;

public sealed class FactoryAndLifetimeTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Providers_use_their_own_descriptors_after_collection_changes(bool warmFirst, bool restoreDescriptors)
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddScoped<Guid0Handler>();
        services.AddZendiator();
        using var first = services.BuildServiceProvider();
        using var firstScope = first.CreateScope();
        var firstMediator = firstScope.ServiceProvider.GetRequiredService<IZendiator>();
        Guid? original = warmFirst ? await firstMediator.SendAsync(new Guid0(), token) : null;

        services.RemoveAll<IZendiator>();
        services.AddTransient<Guid0Handler>();
        services.AddZendiator();
        using var second = services.BuildServiceProvider();
        using var secondScope = second.CreateScope();
        if (restoreDescriptors)
            services.RemoveAll<Guid0Handler>().AddScoped<Guid0Handler>();
        var secondMediator = secondScope.ServiceProvider.GetRequiredService<IZendiator>();
        var secondA = await secondMediator.SendAsync(new Guid0(), token);
        var secondB = await secondMediator.SendAsync(new Guid0(), token);
        Assert.NotEqual(secondA, secondB);
        var firstA = await firstMediator.SendAsync(new Guid0(), token);
        Assert.Equal(firstScope.ServiceProvider.GetRequiredService<Guid0Handler>().Id, firstA);
        Assert.Equal(firstA, await firstMediator.SendAsync(new Guid0(), token));
        if (original.HasValue)
            Assert.Equal(original.Value, firstA);
    }

    [Fact]
    public void Singleton_mediator_with_scoped_handler_is_rejected_at_registration()
    {
        var services = new ServiceCollection();
        services.AddScoped<Val0Handler>();
        Assert.Throws<InvalidOperationException>(() => services.AddZendiator(c => c.Lifetime = ServiceLifetime.Singleton));
    }

    [Fact]
    public async Task Mixed_lifetimes_keep_scoped_middleware_and_resolve_transients_per_send()
    {
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        services.AddScoped<PipeB0>(_ =>
        {
            Interlocked.Increment(ref PipeB0.FactoryCalls);
            return new PipeB0();
        });
        services.AddTransient<PipeB1>(_ =>
        {
            Interlocked.Increment(ref PipeB1.FactoryCalls);
            return new PipeB1();
        });
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        for (var i = 0; i < 3; i++)
            Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), TestContext.Current.CancellationToken));
        Assert.Equal(1, PipeB0.FactoryCalls);
        Assert.Equal(3, PipeB1.FactoryCalls);
        Assert.Equal(3, PipeB2.HandleCalls);
        Assert.Equal(1, PipeHandler.Constructions);
    }

    [Fact]
    public async Task Transient_mediator_never_captures_a_transient_factory_result()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        var first = new ProbeHandler { Marker = 7 };
        var calls = 0;
        services.AddTransient<ProbeHandler>(_ =>
        {
            var c = Interlocked.Increment(ref calls);
            return c <= 2 ? first : new ProbeHandler { Marker = c };
        });
        services.AddZendiator(c => c.Lifetime = ServiceLifetime.Transient);
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var one = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var two = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.NotSame(one, two);
        Assert.Equal(7, await one.SendAsync(new ProbeReq(), token));
        Assert.Equal(7, await two.SendAsync(new ProbeReq(), token));
        Assert.Equal(3, await one.SendAsync(new ProbeReq(), token));
        Assert.Equal(4, await two.SendAsync(new ProbeReq(), token));
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task Closed_middleware_applies_only_to_matching_request()
    {
        TestCounters.ResetAll();
        var services = new ServiceCollection();
        services.AddZendiator();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(42, await mediator.SendAsync(new Val0(41), TestContext.Current.CancellationToken));
        Assert.Equal(0, PipeB0.HandleCalls);
        Assert.Equal(1001, await mediator.SendAsync(new PipeReq(1), TestContext.Current.CancellationToken));
        Assert.Equal(1, PipeB0.HandleCalls);
        Assert.Equal(1, PipeB1.HandleCalls);
        Assert.Equal(1, PipeB2.HandleCalls);
    }
}
