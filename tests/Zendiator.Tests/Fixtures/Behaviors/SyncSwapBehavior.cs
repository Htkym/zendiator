using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class SyncSwapBehavior : ISyncMiddleware<SeenSync, Unit>
{
    public Unit Invoke<TNext>(SeenSync request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<SeenSync, Unit>
    {
        next.Invoke(request, new CancellationTokenSource().Token);
        return default;
    }
}
