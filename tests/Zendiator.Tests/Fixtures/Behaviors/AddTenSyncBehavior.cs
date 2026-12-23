using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class AddTenSyncBehavior : ISyncMiddleware<AddOne, int>
{
    public int Invoke<TNext>(AddOne request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<AddOne, int> =>
        next.Invoke(new AddOne(request.Value + 10), cancellationToken);
}
