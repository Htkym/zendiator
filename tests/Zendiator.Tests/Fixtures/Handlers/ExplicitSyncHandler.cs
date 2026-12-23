using global::Zendiator;

namespace Zendiator.Tests;

[Handler]
public sealed class ExplicitSyncHandler : ISyncRequestHandler<ExplicitSync, int>
{
    int ISyncRequestHandler<ExplicitSync, int>.Handle(ExplicitSync request, CancellationToken cancellationToken) => 7;
}
