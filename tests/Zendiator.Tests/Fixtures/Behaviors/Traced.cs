using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public abstract class Traced<TRequest, TResponse>(Trace trace, string name) : IMiddleware<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async ValueTask<TResponse> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TRequest, TResponse>
    {
        trace.Add(name);
        try
        {
            return await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            trace.Add("/" + name);
        }
    }
}
