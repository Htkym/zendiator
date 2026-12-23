using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ComposedApp.Generated.App;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace ComposedApp;

public static class Program
{
    public static async Task Main()
    {
        var services = new ServiceCollection();
        services.AddScoped<IInventory, InMemoryInventory>();
        services.AddSingleton<IEntityStore<Product>>(new ProductStore(new("p-7", "Keyboard")));
        AppServices.Add(services);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var inventory = scope.ServiceProvider.GetRequiredService<IInventory>();

        Product product = await mediator.SendAsync(new Lookup<Product>("p-7"));
        await mediator.SendAsync(new RefreshInventory(3));
        var sum = mediator.Send(new Sum<Product>(20, 21));
        var count = await mediator.SendAsync(new CachedCount<Product>("current"));
        var attemptsAfterRetry = inventory.PrimaryReadAttempts;
        var cachedCount = await mediator.SendAsync(new CachedCount<Product>("current"));
        var attemptsAfterCacheHit = inventory.PrimaryReadAttempts;
        var collected = mediator.SendAll(new CollectCounts<Product>(1));
        var read = await mediator.SendAllAsync(new ReadCounts<Product>(1));
        var numbers = new List<string>();
        await foreach (var item in mediator.StreamAsync(new ReadNumbers(6)))
            numbers.Add(item);

        Console.WriteLine($"Product: {product.Name}");
        Console.WriteLine($"Sum: {sum}");
        Console.WriteLine($"Cached count: {count}");
        Console.WriteLine($"Read attempts after retry: {attemptsAfterRetry}");
        Console.WriteLine($"Cache hit: {cachedCount}");
        Console.WriteLine($"Read attempts after cache hit: {attemptsAfterCacheHit}");
        Console.WriteLine($"SendAll: {string.Join(", ", collected)}");
        Console.WriteLine($"SendAllAsync: {string.Join(", ", read)}");
        Console.WriteLine($"StreamAsync: {string.Join(", ", numbers)}");
    }
}

[ZendiatorComposition("composedApp")]
public sealed class App;

public static class AppServices
{
    public static IServiceCollection Add(IServiceCollection services) => services.AddZendiator<App>(configuration =>
    {
        configuration.AddHandler<LookupHandler<Product>>();
        configuration.AddHandler<RefreshInventoryHandler>();
        configuration.AddHandler<SumHandler<Product>>();
        configuration.AddHandler<CachedCountHandler<Product>>();
        configuration.AddHandler<CachedCollector<Product>>();
        configuration.AddHandler<WarehouseCollector<Product>>();
        configuration.AddHandler<PrimaryReader<Product>>();
        configuration.AddHandler<ReplicaReader<Product>>();
        configuration.AddHandler<ReadNumbersHandler>();
        configuration.UseMiddleware<SumHook<Product>>();
        configuration.UseMiddleware<CountCache<Product>>();
        configuration.UseMiddleware<CollectHook<Product>>();
        configuration.UseMiddleware<ReadHook<Product>>();
        configuration.UseMiddleware<AsText>();
        configuration.UseMiddleware<KeepAtMostForty>();
        configuration.UseMiddleware<TimesTen>();
        configuration.UseMiddleware<KeepEven>();
    });
}

public interface IEntity
{
    string Id
    {
        get;
    }
}
public sealed record Product(string Id, string Name) : IEntity;
public sealed record Lookup<T>(string Id) : IRequest<T> where T : class;
public interface IEntityStore<T> where T : class, IEntity
{
    ValueTask<T> FindAsync(string id, CancellationToken token);
}
public sealed class ProductStore(Product product) : IEntityStore<Product>
{
    public ValueTask<Product> FindAsync(string id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return product.Id == id ? new(product) : ValueTask.FromException<Product>(new KeyNotFoundException(id));
    }
}
[Handler]
public sealed class LookupHandler<T>(IEntityStore<T> store) : IRequestHandler<Lookup<T>, T> where T : class, IEntity
{
    public ValueTask<T> HandleAsync(Lookup<T> request, CancellationToken token) => store.FindAsync(request.Id, token);
}

public interface IInventory
{
    int PrimaryReadAttempts
    {
        get;
    }
    int CachedCount
    {
        get;
    }
    int WarehouseCount
    {
        get;
    }
    ValueTask RefreshAsync(int count, CancellationToken token);
    ValueTask<int> ReadPrimaryAsync(CancellationToken token);
    ValueTask<int> ReadReplicaAsync(CancellationToken token);
}
public sealed class InMemoryInventory : IInventory
{
    private int _count = 2;
    public int PrimaryReadAttempts
    {
        get; private set;
    }
    public int CachedCount => _count;
    public int WarehouseCount => _count + 1;
    public ValueTask RefreshAsync(int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _count = count;
        return ValueTask.CompletedTask;
    }
    public ValueTask<int> ReadPrimaryAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PrimaryReadAttempts++;
        return new(_count);
    }
    public ValueTask<int> ReadReplicaAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new(_count + 1);
    }
}
public sealed record RefreshInventory(int Count) : IRequest;
[Handler]
public sealed class RefreshInventoryHandler(IInventory inventory) : IRequestHandler<RefreshInventory>
{
    public ValueTask HandleAsync(RefreshInventory request, CancellationToken token) => inventory.RefreshAsync(request.Count, token);
}

public sealed record Sum<TMarker>(int Left, int Right) : ISyncRequest<int> where TMarker : class;
[Handler]
public sealed class SumHandler<TMarker> : ISyncRequestHandler<Sum<TMarker>, int> where TMarker : class
{
    public int Handle(Sum<TMarker> request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return request.Left + request.Right;
    }
}
[Middleware]
public sealed class SumHook<TMarker> where TMarker : class
{
    public Sum<TMarker> Before(Sum<TMarker> request, CancellationToken token) => request with { Right = request.Right + 1 };
}

public sealed record CachedCount<TMarker>(string Key) : IRequest<int> where TMarker : class;
public sealed class TransientCountException : Exception;
[Handler]
public sealed class CachedCountHandler<TMarker>(IInventory inventory) : IRequestHandler<CachedCount<TMarker>, int> where TMarker : class
{
    private bool _failFirstRead = true;
    public async ValueTask<int> HandleAsync(CachedCount<TMarker> request, CancellationToken token)
    {
        var count = await inventory.ReadPrimaryAsync(token).ConfigureAwait(false);
        if (_failFirstRead)
        {
            _failFirstRead = false;
            throw new TransientCountException();
        }
        return count;
    }
}
[Middleware(Lifetime = ServiceLifetime.Scoped)]
public sealed class CountCache<TMarker> : IMiddleware<CachedCount<TMarker>, int> where TMarker : class
{
    private readonly Dictionary<string, int> _values = new();
    public async ValueTask<int> InvokeAsync<TNext>(CachedCount<TMarker> request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<CachedCount<TMarker>, int>
    {
        if (_values.TryGetValue(request.Key, out var cached))
            return cached;
        int result;
        try
        {
            result = await next.InvokeAsync(request, token).ConfigureAwait(false);
        }
        catch (TransientCountException) when (!token.IsCancellationRequested)
        {
            result = await next.InvokeAsync(request, token).ConfigureAwait(false);
        }
        _values.Add(request.Key, result);
        return result;
    }
}

public sealed record CollectCounts<TMarker>(int Offset) : ISyncMultiRequest<int> where TMarker : class;
[Handler]
public sealed class CachedCollector<TMarker>(IInventory inventory) : ISyncRequestHandler<CollectCounts<TMarker>, int> where TMarker : class
{
    public int Handle(CollectCounts<TMarker> request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return inventory.CachedCount + request.Offset;
    }
}
[Handler]
public sealed class WarehouseCollector<TMarker>(IInventory inventory) : ISyncRequestHandler<CollectCounts<TMarker>, int> where TMarker : class
{
    public int Handle(CollectCounts<TMarker> request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return inventory.WarehouseCount + request.Offset;
    }
}
[Middleware]
public sealed class CollectHook<TMarker> where TMarker : class
{
    public CollectCounts<TMarker> Before(CollectCounts<TMarker> request, CancellationToken token) => request with { Offset = request.Offset + 1 };
    public int After(CollectCounts<TMarker> request, int response, CancellationToken token) => response + 10;
}

public sealed record ReadCounts<TMarker>(int Offset) : IMultiRequest<int> where TMarker : class;
[Handler]
public sealed class PrimaryReader<TMarker>(IInventory inventory) : IRequestHandler<ReadCounts<TMarker>, int> where TMarker : class
{
    public async ValueTask<int> HandleAsync(ReadCounts<TMarker> request, CancellationToken token) => await inventory.ReadPrimaryAsync(token).ConfigureAwait(false) + request.Offset;
}
[Handler]
public sealed class ReplicaReader<TMarker>(IInventory inventory) : IRequestHandler<ReadCounts<TMarker>, int> where TMarker : class
{
    public async ValueTask<int> HandleAsync(ReadCounts<TMarker> request, CancellationToken token) => await inventory.ReadReplicaAsync(token).ConfigureAwait(false) + request.Offset;
}
[Middleware]
public sealed class ReadHook<TMarker> where TMarker : class
{
    public ValueTask<ReadCounts<TMarker>> BeforeAsync(ReadCounts<TMarker> request, CancellationToken token) => new(request with { Offset = request.Offset + 1 });
    public ValueTask<int> AfterAsync(ReadCounts<TMarker> request, int response, CancellationToken token) => new(response + 20);
}

public sealed record ReadNumbers(int Count) : IStreamRequest<int>;
[Handler]
public sealed class ReadNumbersHandler(IInventory inventory) : IStreamSourceHandler<ReadNumbers, int, NumberCursor>
{
    public ValueTask<NumberCursor> OpenAsync(ReadNumbers request, CancellationToken token) =>
        new(new NumberCursor(inventory, request.Count, token));
}

public sealed class NumberCursor(IInventory inventory, int count, CancellationToken token) : IAsyncEnumerator<int>
{
    private int _index;
    private bool _started;
    public int Current
    {
        get; private set;
    }
    public ValueTask<bool> MoveNextAsync() => _started ? new(Move()) : StartAsync();

    private async ValueTask<bool> StartAsync()
    {
        _started = true;
        _ = inventory.CachedCount;
        await Task.Yield();
        return Move();
    }

    private bool Move()
    {
        token.ThrowIfCancellationRequested();
        if (_index >= count)
            return false;
        Current = ++_index;
        return true;
    }

    public ValueTask DisposeAsync()
    {
        _started = true;
        _index = count;
        return default;
    }
}
[Middleware]
public sealed class KeepEven
{
    public bool Accept(ReadNumbers request, int item, CancellationToken token) => item % 2 == 0;
}
[Middleware]
public sealed class TimesTen
{
    public int Map(ReadNumbers request, int item, CancellationToken token) => item * 10;
}
[Middleware]
public sealed class KeepAtMostForty
{
    public bool Accept(ReadNumbers request, int item, CancellationToken token) => item <= 40;
}
[Middleware]
public sealed class AsText
{
    public string Map(ReadNumbers request, int item, CancellationToken token) => $"number={item}";
}
