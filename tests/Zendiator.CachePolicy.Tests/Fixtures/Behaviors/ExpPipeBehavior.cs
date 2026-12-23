using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Middleware]
public sealed class ExpPipeBehavior : IMiddleware<ExpPipeReq, int>
{
    public static int HandleCalls;

    ValueTask<int> IMiddleware<ExpPipeReq, int>.InvokeAsync<TNext>(ExpPipeReq request, TNext next, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref HandleCalls);
        return next.InvokeAsync(request, cancellationToken);
    }
}
