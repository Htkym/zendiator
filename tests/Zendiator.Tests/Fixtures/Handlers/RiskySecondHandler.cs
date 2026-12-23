using global::Zendiator;

namespace Zendiator.Tests;

[Handler]
public sealed class RiskySecondHandler : IRequestHandler<GetRisky, int>
{
    public static int Calls;
    public ValueTask<int> HandleAsync(GetRisky request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        return new(2);
    }
}
