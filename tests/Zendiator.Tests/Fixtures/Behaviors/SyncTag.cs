using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class SyncTag<TRequest, TResponse> : ISyncMiddleware<TRequest, TResponse>
    where TRequest : ISyncRequest<TResponse>, allows ref struct
    where TResponse : struct
{
    private readonly Trace _trace;
    public SyncTag(Trace trace) => _trace = trace;
    public TResponse Invoke<TNext>(TRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<TRequest, TResponse>
    {
        _trace.Add("tag");
        try
        {
            return next.Invoke(request, cancellationToken);
        }
        finally
        {
            _trace.Add("/tag");
        }
    }
}
