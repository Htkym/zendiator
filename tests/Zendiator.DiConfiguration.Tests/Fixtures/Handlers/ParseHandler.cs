namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class ParseHandler : ISyncRequestHandler<Parse, int>
{
    public int Handle(scoped Parse request, CancellationToken cancellationToken) => request.Data.Length;
}
