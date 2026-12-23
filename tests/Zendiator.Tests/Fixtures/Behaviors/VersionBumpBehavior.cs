using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class VersionBumpBehavior : IMiddleware<GetVersion, int>
{
    public ValueTask<int> InvokeAsync<TNext>(GetVersion request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<GetVersion, int> =>
        next.InvokeAsync(new GetVersion(request.V + 100), cancellationToken);
}
