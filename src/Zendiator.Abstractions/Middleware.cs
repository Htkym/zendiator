using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class MiddlewareAttribute : Attribute
{
    public MiddlewareAttribute()
    {
    }

    public MiddlewareAttribute(Type middleware) => Middleware = middleware;

    public Type? Middleware
    {
        get;
    }
    public ServiceLifetime Lifetime { get; set; } = ServiceLifetime.Scoped;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class UseMiddlewareAttribute<T> : Attribute;

public readonly record struct SendExitInfo(bool Success, Exception? Error);

public readonly struct UnionOutcome<T>
{
    private readonly T _value;

    public UnionOutcome(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
        HasValue = true;
    }

    public bool HasValue
    {
        get;
    }
    public T Value => HasValue ? _value : throw new InvalidOperationException();
    public static implicit operator UnionOutcome<T>(T value) => new(value);
}

public interface IContinuation<TRequest, TResponse>
{
    ValueTask<TResponse> InvokeAsync(TRequest request, CancellationToken token);
}

public interface ISyncContinuation<TRequest, TResponse> where TRequest : allows ref struct
{
    TResponse Invoke(scoped TRequest request, CancellationToken token);
}

public interface IMiddleware<TRequest, TResponse>
{
    ValueTask<TResponse> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<TRequest, TResponse>;
}

public interface ISyncMiddleware<TRequest, TResponse> where TRequest : allows ref struct
{
    TResponse Invoke<TNext>(scoped TRequest request, TNext next, CancellationToken token)
        where TNext : struct, ISyncContinuation<TRequest, TResponse>;
}
