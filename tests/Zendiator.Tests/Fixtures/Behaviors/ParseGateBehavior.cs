using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class ParseGateBehavior : ISyncMiddleware<ParseRequest, int>
{
    public int Invoke<TNext>(scoped ParseRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<ParseRequest, int> =>
        request.Data.Length > 0 ? next.Invoke(request, cancellationToken) : -1;
}
