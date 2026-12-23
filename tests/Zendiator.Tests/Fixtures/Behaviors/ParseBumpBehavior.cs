using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class ParseBumpBehavior : ISyncMiddleware<ParseRequest, int>
{
    public int Invoke<TNext>(ParseRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<ParseRequest, int> =>
        next.Invoke(request, cancellationToken) + 1000;
}
