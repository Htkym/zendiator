namespace Zendiator.DiConfiguration.Tests;

[Middleware]
public sealed class DiSyncBehavior<TRequest, TResponse> : ISyncMiddleware<TRequest, TResponse>
    where TRequest : ISyncRequest<TResponse>, allows ref struct
{
    public static int Calls;
    public TResponse Invoke<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<TRequest, TResponse>
    {
        Interlocked.Increment(ref Calls);
        return next.Invoke(request, cancellationToken);
    }
}
