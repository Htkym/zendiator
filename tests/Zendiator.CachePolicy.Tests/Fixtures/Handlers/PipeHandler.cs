using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Zendiator.CachePolicy.Tests;

[Handler(Lifetime = ServiceLifetime.Scoped)]
[UseMiddleware<PipeB0>]
[UseMiddleware<PipeB1>]
[UseMiddleware<PipeB2>]
public sealed class PipeHandler : IRequestHandler<PipeReq, int>
{
    public static int FactoryCalls;
    public static int Constructions;

    public PipeHandler() => Interlocked.Increment(ref Constructions);

    public ValueTask<int> HandleAsync(PipeReq request, CancellationToken cancellationToken) => new(request.Value + 1000);
}
