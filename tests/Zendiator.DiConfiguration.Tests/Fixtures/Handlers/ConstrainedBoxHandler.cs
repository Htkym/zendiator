namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class ConstrainedBoxHandler<T> : ISyncRequestHandler<ConstrainedBox<T>, int> where T : struct, allows ref struct
{
    public int Handle(scoped ConstrainedBox<T> request, CancellationToken cancellationToken) => 17;
}
