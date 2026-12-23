namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class WipeHandler : ISyncRequestHandler<Wipe>
{
    public static List<int> Got { get; } = [];
    public void Handle(Wipe request, CancellationToken cancellationToken) => Got.Add(request.Id);
}
