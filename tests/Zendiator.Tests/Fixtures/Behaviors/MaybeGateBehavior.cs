using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class MaybeGateBehavior : IMiddleware<GetMaybe, int>
{
    public ValueTask<int> InvokeAsync<TNext>(GetMaybe request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<GetMaybe, int> =>
        request.Open ? next.InvokeAsync(request, cancellationToken) : new(0);
}
