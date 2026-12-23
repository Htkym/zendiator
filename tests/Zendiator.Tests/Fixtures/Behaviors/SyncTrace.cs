using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class SyncTrace<TRequest, TResponse>(Trace trace) : ISyncMiddleware<TRequest, TResponse>
    where TRequest : ISyncRequest<TResponse>, allows ref struct
    where TResponse : struct
{
    public TResponse Invoke<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<TRequest, TResponse>
    {
        trace.Add("sync");
        try
        {
            return next.Invoke(request, cancellationToken);
        }
        finally
        {
            trace.Add("/sync");
        }
    }
}
