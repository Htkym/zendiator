using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class SyncVoidTrace<TRequest>(Trace trace) : ISyncMiddleware<TRequest, Unit>
    where TRequest : ISyncRequest, allows ref struct
{
    public Unit Invoke<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<TRequest, Unit>
    {
        trace.Add("sync-void");
        try
        {
            next.Invoke(request, cancellationToken);
        }
        finally
        {
            trace.Add("/sync-void");
        }

        return default;
    }
}
