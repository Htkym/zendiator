namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class AddSyncHandlerB : ISyncRequestHandler<AddSync, int>
{
    public int Handle(AddSync request, CancellationToken cancellationToken) => request.Value + 2;
}
