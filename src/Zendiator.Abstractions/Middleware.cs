using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

/// <summary>Marks a lifecycle middleware type or associates a custom attribute with a middleware type.</summary>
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

/// <summary>Applies middleware to a message or handler after the stages selected by the composition.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class UseMiddlewareAttribute<T> : Attribute;

public readonly record struct SendExitInfo(bool Success, Exception? Error);

/// <summary>Return the default value from Before to continue or supply a case of the response union to stop dispatch.</summary>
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

/// <summary>Controls asynchronous dispatch. Await each operation returned by the continuation once before retrying.</summary>
public interface IMiddleware<TRequest, TResponse>
{
    ValueTask<TResponse> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<TRequest, TResponse>;
}

/// <summary>Controls synchronous dispatch. The request and continuation stay within the invocation.</summary>
public interface ISyncMiddleware<TRequest, TResponse> where TRequest : allows ref struct
{
    TResponse Invoke<TNext>(scoped TRequest request, TNext next, CancellationToken token)
        where TNext : struct, ISyncContinuation<TRequest, TResponse>;
}
