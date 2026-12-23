using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class SumBumpBehavior : ISyncMiddleware<SumSync, int>
{
    public int Invoke<TNext>(SumSync request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<SumSync, int> =>
        next.Invoke(request, cancellationToken) + 1;
}
