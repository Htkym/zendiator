namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class ConstructHandler<T> : IRequestHandler<Construct<T>, T> where T : new()
{
    public ValueTask<T> HandleAsync(Construct<T> request, CancellationToken cancellationToken) => new(new T());
}
