namespace Zendiator.Testing;

public static class ZendiatorTest
{
    public static TestMediator Create<THandler>(object[]? middlewares = null, ZendiatorSpy? spy = null, params object[] services) =>
        throw new InvalidOperationException("Use a direct Create<THandler> call with a middleware collection expression.");
}

public sealed class ZendiatorSpy
{
    private readonly Dictionary<Type, Func<object, CancellationToken, ValueTask<object?>>> _replies = [];
    private readonly List<object> _calls = [];
    public IReadOnlyList<object> Calls => _calls;

    public void Replace<TRequest, TResult>(Func<TRequest, CancellationToken, ValueTask<TResult>> reply)
        where TRequest : IRequest<TResult>
    {
        ArgumentNullException.ThrowIfNull(reply);
        _replies[typeof(TRequest)] = (request, token) => ZendiatorRuntime.Box(reply((TRequest)request, token));
    }

    internal bool TryReply(object request, CancellationToken token, out ValueTask<object?> result)
    {
        _calls.Add(request);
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

public sealed class TestServices(object[]? middlewares, object[] services) : IServiceProvider
{
    private readonly Dictionary<Type, object> _services = (middlewares ?? []).Concat(services).ToDictionary(s => s.GetType());

    public void Add<T>(T value) where T : notnull => _services.TryAdd(typeof(T), value);

    public object? GetService(Type type) => _services.TryGetValue(type, out var value) ? value :
        _services.Values.SingleOrDefault(type.IsInstanceOfType);
}
