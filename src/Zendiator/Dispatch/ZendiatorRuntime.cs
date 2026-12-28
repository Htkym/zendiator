using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

public static class ZendiatorRuntime
{
    public static ArgumentException UnknownRequest() => new("Unknown request type.", "request");

    public static void Release<T>(T state) where T : IDisposable => state?.Dispose();
    public static ValueTask ReleaseAsync<T>(T state) where T : IAsyncDisposable => state?.DisposeAsync() ?? default;

    public static class Shared<T> where T : new()
    {
        public static readonly T Instance = new();
    }

    private static class SharedRegistration<T> where T : new()
    {
        internal static readonly ServiceDescriptor Descriptor = ServiceDescriptor.Singleton(typeof(T), static _ => Shared<T>.Instance!);
    }

    public sealed class Registration
    {
        private readonly IServiceCollection _services;
        private readonly Dictionary<Type, ServiceDescriptor> _existing;
        private HashSet<Type>? _transients;
        private HashSet<Type>? _overrides;
        private bool _scoped;

        public Registration(IServiceCollection services)
        {
            _services = services;
            _existing = new(services.Count);
            foreach (var descriptor in services)
                if (!descriptor.IsKeyedService)
                    _existing[descriptor.ServiceType] = descriptor;
        }

        public void Stateless<T>() where T : new()
        {
            if (!_existing.TryGetValue(typeof(T), out var descriptor))
                _services.Add(_existing[typeof(T)] = SharedRegistration<T>.Descriptor);
            else if (descriptor != SharedRegistration<T>.Descriptor)
            {
                (_overrides ??= []).Add(typeof(T));
                Track(typeof(T), descriptor.Lifetime);
            }
        }

        public void Scoped<T>() where T : class, new() => Add(typeof(T), ServiceLifetime.Scoped, static _ => new T());

        public void Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(
            ServiceLifetime lifetime, Func<IServiceProvider, T> create, params ReadOnlySpan<Type> dependencies) where T : class
        {
            if (RuntimeFeature.IsDynamicCodeCompiled && _services is ServiceCollection && AllInstances(dependencies))
                Add(typeof(T), lifetime, create, typeof(T));
            else
                Add(typeof(T), lifetime, create);
        }

        private bool AllInstances(ReadOnlySpan<Type> dependencies)
        {
            foreach (var type in dependencies)
                if (!_existing.TryGetValue(type, out var service) || service.ImplementationInstance == null)
                    return false;
            return !dependencies.IsEmpty;
        }

        public void AddValue<T>(ServiceLifetime lifetime, Func<IServiceProvider, object> create) where T : struct =>
            Add(typeof(T), lifetime, create);

        public void AddShared<T>(Func<IServiceProvider, object> shared, Func<IServiceProvider, object> create,
            params ReadOnlySpan<Type> dependencies)
        {
            var lifetime = ServiceLifetime.Singleton;
            var custom = _existing.ContainsKey(typeof(T));
            foreach (var dependency in dependencies)
            {
                custom |= _overrides?.Contains(dependency) == true;
                if (_existing[dependency].Lifetime > lifetime)
                    lifetime = _existing[dependency].Lifetime;
            }
            if (custom)
                (_overrides ??= []).Add(typeof(T));
            Add(typeof(T), lifetime, custom ? create : shared);
        }

        public void Fused<T>(ServiceLifetime? mediatorLifetime, ServiceLifetime lifetime, Func<IServiceProvider, T> resolve,
            Func<IServiceProvider, T> create) where T : class
        {
            if (mediatorLifetime is null or ServiceLifetime.Scoped)
                Add(typeof(T), ServiceLifetime.Scoped, resolve);
            else
            {
                (_overrides ??= []).Add(typeof(T));
                Add(typeof(T), lifetime, create);
            }
        }

        private void Add(Type type, ServiceLifetime lifetime, Func<IServiceProvider, object> create,
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type? implementation = null)
        {
            if (_existing.TryGetValue(type, out var existing))
            {
                (_overrides ??= []).Add(type);
                lifetime = existing.Lifetime;
            }
            else
                _services.Add(_existing[type] = implementation == null ? new ServiceDescriptor(type, create, lifetime) :
                    new ServiceDescriptor(type, implementation, lifetime));
            Track(type, lifetime);
        }

        private void Track(Type type, ServiceLifetime lifetime)
        {
            _scoped |= lifetime != ServiceLifetime.Singleton;
            if (lifetime == ServiceLifetime.Transient)
                (_transients ??= []).Add(type);
        }

        public void RequireScope() => _scoped = true;

        public IServiceCollection Register<T>(ServiceLifetime? lifetime, Func<IServiceProvider, HashSet<Type>?, HashSet<Type>?, T> create)
            where T : class
        {
            if (_scoped && lifetime == ServiceLifetime.Singleton)
                throw new InvalidOperationException("A singleton mediator cannot capture scoped services.");
            var shared = _overrides;
            var transient = _transients;
            _services.Add(new ServiceDescriptor(typeof(T), sp => create(sp, shared, transient),
                lifetime ?? (_scoped ? ServiceLifetime.Scoped : ServiceLifetime.Singleton)));
            return _services;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T GetOrResolve<T>(IServiceProvider sp, ref T? slot, HashSet<Type>? transients) where T : class
    {
        if (Volatile.Read(ref slot) is { } cached)
            return cached;
        var value = sp.GetRequiredService<T>();
        if (transients?.Contains(typeof(T)) == true)
            return value;
        Volatile.Write(ref slot, value);
        return value;
    }

    public struct ServiceCache(IServiceProvider services, HashSet<Type>? transients, int count)
    {
        private object? _first;
        private int _key;
        private object? _storage = transients;
        public readonly IServiceProvider Services => services;
        public readonly bool IsEmpty => _key == 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T GetOrResolve<T>(int index, CancellationToken token = default) where T : class
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _key) == index + 1 && Volatile.Read(ref _first) is T first)
                return first;
            if (Volatile.Read(ref _storage) is object?[] pages && Volatile.Read(ref pages[index >> 2]) is object?[] page &&
                Volatile.Read(ref page[index & 3]) is T cached)
                return cached;
            return Resolve<T>(index);
        }

        private T Resolve<T>(int index) where T : class
        {
            var value = services.GetRequiredService<T>();
            var storage = Volatile.Read(ref _storage);
            var pages = storage as object?[];
            var transient = pages == null ? (HashSet<Type>?)storage : (HashSet<Type>?)pages[pages.Length - 1];
            if (transient?.Contains(typeof(T)) == true)
                return value;
            var key = Interlocked.CompareExchange(ref _key, index + 1, 0);
            if (key == 0 || key == index + 1)
            {
                Volatile.Write(ref _first, value);
                return value;
            }
            if (pages is null)
            {
                pages = new object?[((count + 3) >> 2) + 1];
                pages[pages.Length - 1] = transient;
                pages = Interlocked.CompareExchange(ref _storage, pages, storage) as object?[] ?? pages;
            }
            ref var slot = ref pages[index >> 2];
            var page = (object?[]?)Volatile.Read(ref slot);
            if (page is null)
            {
                page = new object?[4];
                page = (object?[]?)Interlocked.CompareExchange(ref slot, page, null) ?? page;
            }
            Volatile.Write(ref page[index & 3], value);
            return value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ValueTask<object?> Box<T>(ValueTask<T> operation) =>
        operation.IsCompletedSuccessfully ? new((object?)operation.Result) : Await(operation);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private static async ValueTask<object?> Await<T>(ValueTask<T> operation) => await operation.ConfigureAwait(false);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ValueTask<object?> Box(ValueTask operation)
    {
        if (!operation.IsCompletedSuccessfully)
            return Await(operation);
        operation.GetAwaiter().GetResult();
        return default;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private static async ValueTask<object?> Await(ValueTask operation)
    {
        await operation.ConfigureAwait(false);
        return null;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<Unit> AsUnit(ValueTask operation)
    {
        await operation.ConfigureAwait(false);
        return default;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public static async ValueTask Ignore(ValueTask<Unit> operation) => await operation.ConfigureAwait(false);
}
