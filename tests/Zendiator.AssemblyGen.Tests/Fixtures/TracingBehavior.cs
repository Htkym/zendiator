using global::Zendiator;

namespace Zendiator.AssemblyGen.Tests;

[Middleware]
public sealed class TracingBehavior<TRequest, TResponse>(Trace trace) : IMiddleware<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async ValueTask<TResponse> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TRequest, TResponse>
    {
        trace.Events.Add("before");
        try
        {
            return await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            trace.Events.Add("after");
        }
    }
}
