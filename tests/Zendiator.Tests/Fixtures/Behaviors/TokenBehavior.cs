using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class TokenBehavior : IMiddleware<ChangeToken, CancellationToken>
{
    public ValueTask<CancellationToken> InvokeAsync<TNext>(ChangeToken request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<ChangeToken, CancellationToken> => next.InvokeAsync(request, request.Replacement);
}
