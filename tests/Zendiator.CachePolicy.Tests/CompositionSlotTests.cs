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
        object?[]? block = null;
        T Get<T>(int index) where T : class => ZendiatorRuntime.GetOrResolve<T>(scope.ServiceProvider, ref block, index, null);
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
        object?[]? block = null;
        SlotSecond? second = null;
        SlotThird? third = null;
        using var provider = new ServiceCollection().AddScoped(sp =>
        {
            second = ZendiatorRuntime.GetOrResolve<SlotSecond>(sp, ref block, 1, null);
            third = ZendiatorRuntime.GetOrResolve<SlotThird>(sp, ref block, 2, null);
            return new SlotFirst();
        }).AddScoped<SlotSecond>().AddScoped<SlotThird>().BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var first = ZendiatorRuntime.GetOrResolve<SlotFirst>(sp, ref block, 0, null);
        Assert.Same(first, ZendiatorRuntime.GetOrResolve<SlotFirst>(sp, ref block, 0, null));
        Assert.Same(second, ZendiatorRuntime.GetOrResolve<SlotSecond>(sp, ref block, 1, null));
        Assert.Same(third, ZendiatorRuntime.GetOrResolve<SlotThird>(sp, ref block, 2, null));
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
        object?[]? block = null;
        Assert.Throws<InvalidOperationException>(() => ZendiatorRuntime.GetOrResolve<SlotFirst>(provider, ref block, 0, null));
        Assert.Throws<InvalidOperationException>(() => ZendiatorRuntime.GetOrResolve<SlotSecond>(provider, ref block, 1, null));
        Assert.Equal(1, calls);
        Assert.Null(block);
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
