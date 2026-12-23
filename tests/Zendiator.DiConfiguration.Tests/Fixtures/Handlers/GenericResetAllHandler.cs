namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class GenericResetAllHandler<T> : ISyncRequestHandler<GenericResetAll<T>>
{
    public int Calls;
    public void Handle(GenericResetAll<T> request, CancellationToken cancellationToken) => Calls++;
}
