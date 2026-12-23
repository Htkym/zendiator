using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class BroadcastBehavior : IMiddleware<Broadcast, Unit>
{
    public static int Calls;
    public ValueTask<Unit> InvokeAsync<TNext>(Broadcast request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<Broadcast, Unit>
    {
        Interlocked.Increment(ref Calls);
        return next.InvokeAsync(request, cancellationToken);
    }
}
