using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class Validation : IMiddleware<Validate, Outcome>
{
    public ValueTask<Outcome> InvokeAsync<TNext>(Validate request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<Validate, Outcome> => request.Valid
            ? next.InvokeAsync(request, cancellationToken) : new(new Outcome(false));
}
