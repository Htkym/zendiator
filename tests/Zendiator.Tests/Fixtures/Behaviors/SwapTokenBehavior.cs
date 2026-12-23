using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class SwapTokenBehavior : IMiddleware<SeenToken, Unit>
{
    public ValueTask<Unit> InvokeAsync<TNext>(SeenToken request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<SeenToken, Unit> =>
        next.InvokeAsync(request, new CancellationTokenSource().Token);
}
