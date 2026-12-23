using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Middleware]
public sealed class AddTenBehavior : IMiddleware<AddReq, int>
{
    public static int HandleCalls;

    public ValueTask<int> InvokeAsync<TNext>(AddReq request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<AddReq, int>
    {
        Interlocked.Increment(ref HandleCalls);
        return next.InvokeAsync(new AddReq(request.Value + 10), cancellationToken);
    }
}
