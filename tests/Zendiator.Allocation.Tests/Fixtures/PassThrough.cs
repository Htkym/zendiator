using Zendiator;

namespace Zendiator.Allocation.Tests;

[Middleware]
public sealed class PassThrough : IMiddleware<Ping, int>
{
    public ValueTask<int> InvokeAsync<TNext>(Ping request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<Ping, int>
        => next.InvokeAsync(request, cancellationToken);
}
