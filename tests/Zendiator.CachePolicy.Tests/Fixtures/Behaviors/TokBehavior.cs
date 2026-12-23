using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Middleware]
public sealed class TokBehavior : IMiddleware<TokReq, CancellationToken>
{
    public static int HandleCalls;

    public ValueTask<CancellationToken> InvokeAsync<TNext>(TokReq request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TokReq, CancellationToken>
    {
        Interlocked.Increment(ref HandleCalls);
        return next.InvokeAsync(request, request.Replacement);
    }
}
