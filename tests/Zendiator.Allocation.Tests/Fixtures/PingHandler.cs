using Zendiator;

namespace Zendiator.Allocation.Tests;

[Handler]
public sealed class PingHandler : IRequestHandler<Ping, int>
{
    public ValueTask<int> HandleAsync(Ping request, CancellationToken cancellationToken) => new(request.Value);
}
