using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class AddOneRetryBehavior : ISyncMiddleware<AddOne, int>
{
    public int Invoke<TNext>(AddOne request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<AddOne, int>
    {
        next.Invoke(request, cancellationToken);
        return next.Invoke(request, cancellationToken);
    }
}
