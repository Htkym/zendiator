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

    public sealed class Registration(IServiceCollection services)
    {
        private readonly Dictionary<Type, ServiceDescriptor> _existing = services
            .Where(d => !d.IsKeyedService)
            .GroupBy(d => d.ServiceType)
            .ToDictionary(g => g.Key, g => g.Last());
        private HashSet<Type>? _transients;
        private HashSet<Type>? _overrides;
        private bool _scoped;

        public void Stateless<T>()
        {
            if (_existing.TryGetValue(typeof(T), out var descriptor))
            {
                (_overrides ??= []).Add(typeof(T));
                Track(typeof(T), descriptor.Lifetime);
            }
        }

        public void Add<T, TDependency>(ServiceLifetime lifetime, Func<TDependency, T> create)
            where T : class where TDependency : notnull
        {
            if (_existing.TryGetValue(typeof(TDependency), out var dependency) && dependency.ImplementationInstance is TDependency instance)
                Add<T>(lifetime, _ => create(instance));
            else
                Add<T>(lifetime, sp => create(sp.GetRequiredService<TDependency>()));
        }

        public void Add<T>(ServiceLifetime lifetime, Func<IServiceProvider, T> create) where T : class =>
            Add(typeof(T), lifetime, create);

        public void AddValue<T>(ServiceLifetime lifetime, Func<IServiceProvider, object> create) where T : struct =>
            Add(typeof(T), lifetime, create);

        public void AddShared<T>(Func<IServiceProvider, object> create, params Type[] dependencies)
        {
            var lifetime = ServiceLifetime.Singleton;
            foreach (var dependency in dependencies)
                if (_existing[dependency].Lifetime > lifetime)
                    lifetime = _existing[dependency].Lifetime;
            Add(typeof(T), lifetime, create);
        }

        private void Add(Type type, ServiceLifetime lifetime, Func<IServiceProvider, object> create)
        {
            if (_existing.TryGetValue(type, out var existing))
                lifetime = existing.Lifetime;
            else
                services.Add(_existing[type] = new ServiceDescriptor(type, create, lifetime));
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
            services.Add(new ServiceDescriptor(typeof(T), sp => create(sp, shared, transient),
                lifetime ?? (_scoped ? ServiceLifetime.Scoped : ServiceLifetime.Singleton)));
            return services;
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T GetOrResolve<T>(IServiceProvider sp, ref object?[]? block, int index, HashSet<Type>? transients) where T : class
    {
        var slots = Volatile.Read(ref block);
        if (slots is not null && Volatile.Read(ref slots[index]) is T cached)
            return cached;
        var value = sp.GetRequiredService<T>();
        if (transients?.Contains(typeof(T)) == true)
            return value;
        if (slots is null)
        {
            slots = new object?[4];
            slots = Interlocked.CompareExchange(ref block, slots, null) ?? slots;
        }
        Volatile.Write(ref slots[index], value);
        return value;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<object?> Box<T>(ValueTask<T> operation) => await operation.ConfigureAwait(false);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<object?> Box(ValueTask operation)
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
