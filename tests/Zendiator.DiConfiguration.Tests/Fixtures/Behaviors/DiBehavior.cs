namespace Zendiator.DiConfiguration.Tests;

[Middleware]
public sealed class DiBehavior<TRequest, TResponse> : IMiddleware<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public static int Calls;
    public ValueTask<TResponse> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TRequest, TResponse>
    {
        Interlocked.Increment(ref Calls);
        return next.InvokeAsync(request, cancellationToken);
    }
}
