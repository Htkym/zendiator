using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class ParseFinalBehavior(Trace trace) : ISyncMiddleware<ParseRequest, int>
{
    public int Invoke<TNext>(ParseRequest request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, ISyncContinuation<ParseRequest, int>
    {
        trace.Add("final");
        try
        {
            return next.Invoke(request, cancellationToken);
        }
        finally
        {
            trace.Add("/final");
        }
    }
}
