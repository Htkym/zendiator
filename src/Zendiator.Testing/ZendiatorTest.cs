using Microsoft.Extensions.DependencyInjection;
using Zendiator.Streaming;

namespace Zendiator.Testing;

public static class ZendiatorTest
{
    public static TestMediator Create<THandler>(object[]? middlewares = null, ZendiatorSpy? spy = null, params object[] services) =>
        throw new InvalidOperationException("Use a direct Create<THandler> call with a middleware collection expression.");
}

public sealed class ZendiatorSpy
{
    private readonly Dictionary<Type, Func<object, CancellationToken, ValueTask<object?>>> _replies = [];
    private readonly Dictionary<Type, Func<object, CancellationToken, object?>> _sync = [];
    private readonly Dictionary<Type, Func<object, CancellationToken, ValueTask>> _publishers = [];
    private readonly Dictionary<Type, Action<object, CancellationToken>> _syncPublishers = [];
    private readonly Dictionary<Type, Func<object, CancellationToken, object>> _streams = [];
    private readonly List<object> _calls = [];
    public IReadOnlyList<object> Calls => _calls;

    public void Replace<TRequest, TResult>(Func<TRequest, CancellationToken, ValueTask<TResult>> reply)
        where TRequest : IRequest<TResult>
    {
        ArgumentNullException.ThrowIfNull(reply);
        _replies[typeof(TRequest)] = (request, token) => ZendiatorRuntime.Box(reply((TRequest)request, token));
    }

    public void ReplaceSync<TRequest, TResult>(Func<TRequest, CancellationToken, TResult> reply)
        where TRequest : ISyncRequest<TResult>
    {
        ArgumentNullException.ThrowIfNull(reply);
        _sync[typeof(TRequest)] = (request, token) => reply((TRequest)request, token);
    }

    public void ReplaceSync<TRequest>(Action<TRequest, CancellationToken> reply) where TRequest : ISyncRequest
    {
        ArgumentNullException.ThrowIfNull(reply);
        _sync[typeof(TRequest)] = (request, token) =>
        {
            reply((TRequest)request, token);
            return null;
        };
    }

    public void ReplacePublish<T>(Action<T, CancellationToken> publish) where T : INotification
    {
        ArgumentNullException.ThrowIfNull(publish);
        _syncPublishers[typeof(T)] = (message, token) => publish((T)message, token);
    }

    public void ReplacePublishAsync<T>(Func<T, CancellationToken, ValueTask> publish) where T : INotification
    {
        ArgumentNullException.ThrowIfNull(publish);
        _publishers[typeof(T)] = (message, token) => publish((T)message, token);
    }

    public void ReplaceStream<TRequest, TItem>(Func<TRequest, CancellationToken, IAsyncEnumerable<TItem>> stream)
        where TRequest : IStreamRequest<TItem>
    {
        ArgumentNullException.ThrowIfNull(stream);
        _streams[typeof(TRequest)] = (request, token) => stream((TRequest)request, token);
    }

    public void Record(object message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_calls)
            _calls.Add(message);
    }

    public bool TrySend(object request, CancellationToken token, out object? result)
    {
        token.ThrowIfCancellationRequested();
        Record(request);
        if (_sync.TryGetValue(request.GetType(), out var reply))
        {
            result = reply(request, token);
            return true;
        }
        result = null;
        return false;
    }

    public bool TryPublish(object message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Record(message);
        if (!_syncPublishers.TryGetValue(message.GetType(), out var publish))
            return false;
        publish(message, token);
        return true;
    }

    public bool TryPublishAsync(object message, CancellationToken token, out ValueTask result)
    {
        token.ThrowIfCancellationRequested();
        Record(message);
        if (_publishers.TryGetValue(message.GetType(), out var publish))
        {
            result = publish(message, token);
            return true;
        }
        result = default;
        return false;
    }

    public bool TryStream<TItem>(object request, CancellationToken token, out IAsyncEnumerable<TItem> stream)
    {
        token.ThrowIfCancellationRequested();
        Record(request);
        if (_streams.TryGetValue(request.GetType(), out var open))
        {
            stream = (IAsyncEnumerable<TItem>)open(request, token);
            return true;
        }
        stream = default!;
        return false;
    }

    public static PooledStream<TRequest, TItem> AsPooled<TRequest, TItem>(TRequest request, IAsyncEnumerable<TItem> stream, CancellationToken token) =>
        new(stream, request, token, StreamCursor<TRequest, TItem>.Rent);

    private sealed class StreamCursor<TRequest, TItem> : PooledStreamCursor<TRequest, TItem, StreamCursor<TRequest, TItem>>
    {
        private IAsyncEnumerator<TItem>? _items;
        protected override TItem CurrentCore => _items!.Current;
        protected override ValueTask OpenAsync()
        {
            _items = ((IAsyncEnumerable<TItem>)Owner).GetAsyncEnumerator(Token);
            return default;
        }
        protected override ValueTask<bool> MoveNextCoreAsync() => _items!.MoveNextAsync();
        protected override ValueTask CloseAsync(Exception? error) => _items?.DisposeAsync() ?? default;
        protected override void Clear() => _items = null;
    }

    public static async ValueTask<T> Unbox<T>(ValueTask<object?> reply) => (T)(await reply.ConfigureAwait(false))!;
    public static async ValueTask Ignore(ValueTask<object?> reply) => await reply.ConfigureAwait(false);

    public bool TryReply(object request, CancellationToken token, out ValueTask<object?> result)
    {
        token.ThrowIfCancellationRequested();
        Record(request);
        if (_replies.TryGetValue(request.GetType(), out var reply))
        {
            result = reply(request, token);
            return true;
        }
        result = default;
        return false;
    }
}

public sealed class TestMediator(ZendiatorSpy? spy, Func<object, CancellationToken, ValueTask<object?>> send)
{
    private readonly Dictionary<Type, Func<object, CancellationToken, object?>> _sync = [];
    private readonly Dictionary<Type, Action<object, CancellationToken, PublishStrategy?>> _publish = [];
    private readonly Dictionary<Type, Func<object, CancellationToken, PublishStrategy?, ValueTask>> _publishAsync = [];
    private readonly Dictionary<Type, Func<object, CancellationToken, object>> _streams = [];

    public void RegisterSend<T>(Func<T, CancellationToken, object?> handler) =>
        _sync[typeof(T)] = (request, token) => handler((T)request, token);
    public void RegisterPublish<T>(Action<T, CancellationToken, PublishStrategy?> handler) =>
        _publish[typeof(T)] = (message, token, strategy) => handler((T)message, token, strategy);
    public void RegisterPublishAsync<T>(Func<T, CancellationToken, PublishStrategy?, ValueTask> handler) =>
        _publishAsync[typeof(T)] = (message, token, strategy) => handler((T)message, token, strategy);
    public void RegisterStream<T, TItem>(Func<T, CancellationToken, IAsyncEnumerable<TItem>> handler) =>
        _streams[typeof(T)] = (message, token) => handler((T)message, token);

    public T Send<T>(ISyncRequest<T> request, CancellationToken token = default) => (T)SendCore(request, token)!;
    public void Send(ISyncRequest request, CancellationToken token = default) => SendCore(request, token);

    private object? SendCore(object request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        if (spy != null && spy.TrySend(request, token, out var result))
            return result;
        return _sync.TryGetValue(request.GetType(), out var handler) ? handler(request, token) : throw ZendiatorRuntime.UnknownRequest();
    }

    public void Publish<T>(in T message, CancellationToken token = default, PublishStrategy? strategy = null) where T : INotification
    {
        ArgumentNullException.ThrowIfNull(message);
        token.ThrowIfCancellationRequested();
        if (spy?.TryPublish(message, token) == true)
            return;
        if (_publish.TryGetValue(message.GetType(), out var handler))
            handler(message, token, strategy);
    }

    public ValueTask PublishAsync<T>(T message, CancellationToken token = default, PublishStrategy? strategy = null) where T : INotification
    {
        ArgumentNullException.ThrowIfNull(message);
        token.ThrowIfCancellationRequested();
        if (spy != null && spy.TryPublishAsync(message, token, out var result))
            return result;
        return _publishAsync.TryGetValue(message.GetType(), out var handler) ? handler(message, token, strategy) : default;
    }

    public IAsyncEnumerable<TItem> StreamAsync<TItem>(IStreamRequest<TItem> request, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        if (spy != null && spy.TryStream<TItem>(request, token, out var result))
            return result;
        return _streams.TryGetValue(request.GetType(), out var handler)
            ? (IAsyncEnumerable<TItem>)handler(request, token) : throw ZendiatorRuntime.UnknownRequest();
    }

    public async ValueTask<T> SendAsync<T>(IRequest<T> request, CancellationToken token = default) =>
        (T)(await SendObjectAsync(request, token).ConfigureAwait(false))!;

    public async ValueTask SendAsync(IRequest request, CancellationToken token = default) =>
        await SendObjectAsync(request, token).ConfigureAwait(false);

    public ValueTask<object?> SendObjectAsync(object request, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        return spy != null && spy.TryReply(request, token, out var result) ? result : send(request, token);
    }
}

public sealed class TestServices(object[]? middlewares, object[] services) : IKeyedServiceProvider
{
    private readonly Dictionary<Type, object> _services = (middlewares ?? []).Concat(services).ToDictionary(s => s.GetType());

    public void Add<T>(T value) where T : notnull => _services.TryAdd(typeof(T), value);

    private readonly Dictionary<Type, Func<object>> _factories = [];
    private Dictionary<(Type Type, object Key), Lazy<object>>? _keyed;

    public object? GetKeyedService(Type serviceType, object? serviceKey) =>
        serviceKey == null ? GetService(serviceType) : _keyed?.GetValueOrDefault((serviceType, serviceKey))?.Value;

    public object GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
        GetKeyedService(serviceType, serviceKey) ?? throw new InvalidOperationException($"Missing service {serviceType} for key {serviceKey}.");

    public T Create<T>(Func<IServiceCollection, IServiceCollection> register) where T : class
    {
        var services = new ServiceCollection();
        foreach (var item in _services)
            services.AddSingleton(item.Key, item.Value);
        foreach (var service in register(services))
        {
            if (service.IsKeyedService)
            {
                var key = service.ServiceKey!;
                (_keyed ??= [])[(service.ServiceType, key)] = new(() =>
                    service.KeyedImplementationInstance ?? service.KeyedImplementationFactory?.Invoke(this, key) ??
                    ActivatorUtilities.CreateInstance(this, service.KeyedImplementationType!));
            }
            else if (service.ImplementationFactory is { } factory)
                _factories.TryAdd(service.ServiceType, () => factory(this));
            else if (service.ImplementationInstance is { } instance)
                _services.TryAdd(service.ServiceType, instance);
            else if (service.ImplementationType is { } implementation)
                _factories.TryAdd(service.ServiceType, () => ActivatorUtilities.CreateInstance(this, implementation));
        }
        return this.GetRequiredService<T>();
    }

    public void Set<T>(T value) where T : notnull => _services[typeof(T)] = value;

    public void AddFactory<T>(Func<T> create) where T : notnull => _factories.TryAdd(typeof(T), () => create());

    public object? GetService(Type type)
    {
        if (_services.TryGetValue(type, out var supplied))
            return supplied;
        var compatible = _services.Values.SingleOrDefault(type.IsInstanceOfType);
        if (compatible != null)
            return compatible;
        return _factories.TryGetValue(type, out var create) ? _services[type] = create() : null;
    }
}
