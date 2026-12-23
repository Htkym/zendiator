using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Middleware]
public sealed class GateBehavior : IMiddleware<GateReq, int>
{
    public static int HandleCalls;

    public ValueTask<int> InvokeAsync<TNext>(GateReq request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<GateReq, int>
    {
        Interlocked.Increment(ref HandleCalls);
        return request.Open ? next.InvokeAsync(request, cancellationToken) : new(-1);
    }
}
