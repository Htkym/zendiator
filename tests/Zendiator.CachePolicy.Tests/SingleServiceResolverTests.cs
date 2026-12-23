using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.CachePolicy.Tests;

public sealed class SingleServiceResolverTests
{
    private static Func<Probe> Resolve(IServiceProvider provider, bool blocks, ServiceLifetime lifetime)
    {
        Probe? slot = null;
        HashSet<Type>? transient = lifetime == ServiceLifetime.Transient ? [typeof(Probe)] : null;
        var block = new ZendiatorRuntime.ServiceCache(provider, transient, 1);
        return blocks
            ? () => block.GetOrResolve<Probe>(0, TestContext.Current.CancellationToken)
            : () => ZendiatorRuntime.GetOrResolve(provider, ref slot, transient);
    }

    [Theory]
    [InlineData(false, ServiceLifetime.Transient)]
    [InlineData(true, ServiceLifetime.Transient)]
    [InlineData(false, ServiceLifetime.Scoped)]
    [InlineData(true, ServiceLifetime.Scoped)]
    [InlineData(false, ServiceLifetime.Singleton)]
    [InlineData(true, ServiceLifetime.Singleton)]
    public void Resolution_preserves_dependency_lifetime_and_disposal(bool blocks, ServiceLifetime lifetime)
    {
        IServiceCollection services = new ServiceCollection();
        var calls = 0;
        services.Add(ServiceDescriptor.Describe(typeof(Probe), _ => new Probe(++calls), lifetime));
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var get = Resolve(scope.ServiceProvider, blocks, lifetime);
        Assert.Equal(0, calls);
        var first = get();
        var second = get();
        Assert.Equal(lifetime != ServiceLifetime.Transient, ReferenceEquals(first, second));
        Assert.Equal(lifetime == ServiceLifetime.Transient ? 2 : 1, calls);
        Assert.Equal(0, first.DisposeCalls);
        scope.Dispose();
        var disposed = lifetime == ServiceLifetime.Singleton ? 0 : 1;
        Assert.Equal(disposed, first.DisposeCalls);
        Assert.Equal(disposed, second.DisposeCalls);
        provider.Dispose();
        Assert.Equal(1, first.DisposeCalls);
        Assert.Equal(1, second.DisposeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reentrant_transient_factory_does_not_cache_the_inner_value(bool blocks)
    {
        Func<Probe>? get = null;
        Probe? inner = null;
        var calls = 0;
        using var provider = new ServiceCollection().AddTransient(_ =>
        {
            var id = ++calls;
            if (id == 1)
                inner = get!();
            return new Probe(id);
        }).BuildServiceProvider();
        using var scope = provider.CreateScope();
        get = Resolve(scope.ServiceProvider, blocks, ServiceLifetime.Transient);
        Assert.Equal(1, get().Id);
        Assert.Equal(2, inner!.Id);
        Assert.Equal(3, get().Id);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Warm_capture_allocates_nothing(bool blocks)
    {
        using var provider = new ServiceCollection().AddScoped(_ => new Probe(41)).BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var get = Resolve(scope.ServiceProvider, blocks, ServiceLifetime.Scoped);
        var first = get();
        Probe? last = null;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1024; i++)
            last = get();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Same(first, last);
        Assert.Equal(0, allocated);
    }

    private sealed class Probe(int id) : IDisposable
    {
        internal int Id => id;
        internal int DisposeCalls;
        public void Dispose() => Interlocked.Increment(ref DisposeCalls);
    }
}
