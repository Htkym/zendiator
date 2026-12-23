namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class GenericResetHandler<T> : ISyncRequestHandler<GenericReset<T>>
{
    public int Calls;
    public void Handle(GenericReset<T> request, CancellationToken cancellationToken) => Calls++;
}
