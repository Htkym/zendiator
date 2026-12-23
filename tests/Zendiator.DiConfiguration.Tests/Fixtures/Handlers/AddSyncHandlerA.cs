namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class AddSyncHandlerA : ISyncRequestHandler<AddSync, int>
{
    public int Handle(AddSync request, CancellationToken cancellationToken) => request.Value + 1;
}
