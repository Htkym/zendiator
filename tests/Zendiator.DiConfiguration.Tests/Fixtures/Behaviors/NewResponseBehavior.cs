namespace Zendiator.DiConfiguration.Tests;

[Middleware]
public sealed class NewResponseBehavior<TRequest, TResponse> : IMiddleware<TRequest, TResponse>
    where TRequest : IRequest<TResponse> where TResponse : new()
{
    public static int Calls;
    public ValueTask<TResponse> InvokeAsync<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<TRequest, TResponse>
    {
        Calls++;
        return next.InvokeAsync(request, cancellationToken);
    }
}
