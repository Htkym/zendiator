using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class RetryBehavior : IMiddleware<Retry, int>
{
    public async ValueTask<int> InvokeAsync<TNext>(Retry request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<Retry, int>
    {
        await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        return await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
