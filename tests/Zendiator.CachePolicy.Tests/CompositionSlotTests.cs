using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.CachePolicy.Tests;

[ZendiatorComposition(ClosedServiceCache = ClosedServiceCacheMode.Inline)]
public sealed class Inline;

[ZendiatorComposition(ClosedServiceCache = ClosedServiceCacheMode.LazyBlocks)]
public sealed class Blocks;

public sealed class CompositionSlotTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Composition_caches_isolate_scopes_when_routes_are_warmed_in_opposite_orders(bool reverse)
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddZendiator();
        services.AddZendiator<Inline>();
        services.AddZendiator<Blocks>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();

        async Task<Guid> Dispatch(IServiceProvider sp, bool primeFirst)
        {
            var automatic = sp.GetRequiredService<IZendiator>();
            var inline = sp.GetRequiredService<Generated.Inline.IZendiator>();
            var blocks = sp.GetRequiredService<Generated.Blocks.IZendiator>();
            if (primeFirst)
            {
                Assert.Equal(42, await inline.SendAsync(new Val0(41), token));
                Assert.Equal(1001, await blocks.SendAsync(new PipeReq(1), token));
            }
            var id = await automatic.SendAsync(new Guid0(), token);
            Assert.Equal(id, await blocks.SendAsync(new Guid0(), token));
            Assert.Equal(id, await inline.SendAsync(new Guid0(), token));
            Assert.Equal(1002, await automatic.SendAsync(new PipeReq(2), token));
            Assert.Equal(43, await blocks.SendAsync(new Val0(42), token));
            Assert.Equal(1003, await inline.SendAsync(new PipeReq(3), token));
            Assert.Equal(id, await automatic.SendAsync(new Guid0(), token));
            Assert.Equal(id, await blocks.SendAsync(new Guid0(), token));
            return id;
        }

        var firstId = await Dispatch(first.ServiceProvider, reverse);
        Assert.NotEqual(firstId, await Dispatch(second.ServiceProvider, !reverse));
        Assert.Equal(firstId, await Dispatch(first.ServiceProvider, !reverse));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Array_services_are_not_mistaken_for_block_storage(bool arrayFirst)
    {
        var array = new object[] { "value" };
        var pages = new object[][] { array };
        using var provider = new ServiceCollection().AddSingleton(array).AddSingleton(pages).AddScoped<SlotFirst>().BuildServiceProvider();
        using var scope = provider.CreateScope();
        var block = new ZendiatorRuntime.ServiceCache(scope.ServiceProvider, null, 3);
        T Get<T>(int index) where T : class => block.GetOrResolve<T>(index, TestContext.Current.CancellationToken);
        var first = arrayFirst ? null : Get<SlotFirst>(0);
        Assert.Same(array, Get<object[]>(1));
        Assert.Same(pages, Get<object[][]>(2));
        first ??= Get<SlotFirst>(0);
        Assert.Same(array, Get<object[]>(1));
        Assert.Same(pages, Get<object[][]>(2));
        Assert.Same(first, Get<SlotFirst>(0));
    }

    [Fact]
    public void Reentrant_factory_can_fill_the_same_lazy_block_before_the_outer_resolution()
    {
        ZendiatorRuntime.ServiceCache block = default;
        SlotSecond? second = null;
        SlotThird? third = null;
        using var provider = new ServiceCollection().AddScoped(sp =>
        {
            second = block.GetOrResolve<SlotSecond>(1, TestContext.Current.CancellationToken);
            third = block.GetOrResolve<SlotThird>(2, TestContext.Current.CancellationToken);
            return new SlotFirst();
        }).AddScoped<SlotSecond>().AddScoped<SlotThird>().BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        block = new(scope.ServiceProvider, null, 3);
        var first = block.GetOrResolve<SlotFirst>(0, TestContext.Current.CancellationToken);
        Assert.Same(first, block.GetOrResolve<SlotFirst>(0, TestContext.Current.CancellationToken));
        Assert.Same(second, block.GetOrResolve<SlotSecond>(1, TestContext.Current.CancellationToken));
        Assert.Same(third, block.GetOrResolve<SlotThird>(2, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Missing_service_raises_the_standard_DI_exception_without_another_factory_call()
    {
        var calls = 0;
        using var provider = new ServiceCollection().AddTransient<SlotSecond>(_ =>
        {
            calls++;
            return null!;
        }).BuildServiceProvider();
        var block = new ZendiatorRuntime.ServiceCache(provider, null, 2);
        Assert.Throws<InvalidOperationException>(() => block.GetOrResolve<SlotFirst>(0, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidOperationException>(() => block.GetOrResolve<SlotSecond>(1, TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
        Assert.True(block.IsEmpty);
    }

    [Fact]
    public void Provider_that_resolves_required_services_itself_is_used()
    {
        var provider = new RequiredOnlyProvider();
        SlotFirst? slot = null;
        Assert.Same(provider.Value, ZendiatorRuntime.GetOrResolve(provider, ref slot, null));
        Assert.Same(provider.Value, ZendiatorRuntime.GetOrResolve(provider, ref slot, null));
        Assert.Equal(1, provider.RequiredCalls);
    }

    private sealed class RequiredOnlyProvider : IServiceProvider, ISupportRequiredService
    {
        internal readonly SlotFirst Value = new();
        internal int RequiredCalls;
        public object? GetService(Type serviceType) => null;
        public object GetRequiredService(Type serviceType)
        {
            RequiredCalls++;
            return Value;
        }
    }

    private sealed class SlotFirst;
    private sealed class SlotSecond;
    private sealed class SlotThird;
}
