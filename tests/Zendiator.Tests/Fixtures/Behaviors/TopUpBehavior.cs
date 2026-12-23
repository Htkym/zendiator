using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class TopUpBehavior : IMiddleware<TopUp, Unit>
{
    public ValueTask<Unit> InvokeAsync<TNext>(TopUp request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TopUp, Unit> =>
        next.InvokeAsync(new TopUp(request.UserId + 10), cancellationToken);
}
