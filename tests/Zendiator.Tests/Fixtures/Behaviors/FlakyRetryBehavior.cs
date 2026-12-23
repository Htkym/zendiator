using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class FlakyRetryBehavior : IMiddleware<FlakyCommand, Unit>
{
    public async ValueTask<Unit> InvokeAsync<TNext>(FlakyCommand request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<FlakyCommand, Unit>
    {
        await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        return default;
    }
}
