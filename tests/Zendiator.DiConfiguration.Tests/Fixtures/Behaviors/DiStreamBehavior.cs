namespace Zendiator.DiConfiguration.Tests;

[Middleware]
public sealed class DiStreamBehavior<TRequest, TItem> where TRequest : IStreamRequest<TItem>
{
    public static int Calls;
    public void Before(TRequest request) => Interlocked.Increment(ref Calls);
}
