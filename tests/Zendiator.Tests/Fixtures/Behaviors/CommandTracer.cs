using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class CommandTracer<TRequest>(Trace trace) : IMiddleware<TRequest, Unit>
    where TRequest : IRequest
{
    public async ValueTask<Unit> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TRequest, Unit>
    {
        trace.Add("cmd");
        try
        {
            await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            trace.Add("/cmd");
        }

        return default;
    }
}
