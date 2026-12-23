using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Middleware]
public sealed class RetryTwiceBehavior : IMiddleware<RetryReq, int>
{
    public static int HandleCalls;

    public async ValueTask<int> InvokeAsync<TNext>(RetryReq request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<RetryReq, int>
    {
        Interlocked.Increment(ref HandleCalls);
        await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        return await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
