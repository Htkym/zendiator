using Zendiator;

namespace Zendiator.Allocation.Tests;

[Handler]
public sealed class DirectHandler : IRequestHandler<Direct, int>
{
    public ValueTask<int> HandleAsync(Direct request, CancellationToken cancellationToken) => new(request.Value);
}
