using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Middleware]
public sealed class NullPassBehavior : IMiddleware<RefReq, string?>
{
    public static int HandleCalls;

    public ValueTask<string?> InvokeAsync<TNext>(RefReq request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<RefReq, string?>
    {
        Interlocked.Increment(ref HandleCalls);
        return next.InvokeAsync(null!, cancellationToken);
    }
}
