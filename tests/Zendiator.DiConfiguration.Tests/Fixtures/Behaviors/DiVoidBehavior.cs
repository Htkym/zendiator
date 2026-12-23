namespace Zendiator.DiConfiguration.Tests;

[Middleware]
public sealed class DiVoidBehavior<TRequest> : IMiddleware<TRequest, Unit>
    where TRequest : IRequest
{
    public static int Calls;
    public ValueTask<Unit> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TRequest, Unit>
    {
        Interlocked.Increment(ref Calls);
        return next.InvokeAsync(request, cancellationToken);
    }
}
