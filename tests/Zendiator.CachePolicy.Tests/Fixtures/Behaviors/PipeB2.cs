using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Middleware(Lifetime = ServiceLifetime.Scoped)]
public sealed class PipeB2 : IMiddleware<PipeReq, int>
{
    public static int FactoryCalls;
    public static int Constructions;
    public static int HandleCalls;

    public PipeB2() => Interlocked.Increment(ref Constructions);

    public ValueTask<int> InvokeAsync<TNext>(PipeReq request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<PipeReq, int>
    {
        Interlocked.Increment(ref HandleCalls);
        return next.InvokeAsync(request, cancellationToken);
    }
}
