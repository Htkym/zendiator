using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class GuardBehavior : IMiddleware<GuardedDelete, Unit>
{
    public ValueTask<Unit> InvokeAsync<TNext>(GuardedDelete request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<GuardedDelete, Unit> =>
        request.UserId > 0 ? next.InvokeAsync(request, cancellationToken) : default;
}
