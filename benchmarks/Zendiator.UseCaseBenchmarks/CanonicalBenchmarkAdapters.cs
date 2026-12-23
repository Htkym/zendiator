using Zendiator;

namespace Competitive;

[ZendiatorComposition("Competitive")]
public sealed class App;

[Middleware]
public sealed class CanonicalBefore1
{
    public T Before<T>(T request, CancellationToken token) where T : IWork
    {
        Work.Enter(request, 1);
        return request;
    }
}

[Middleware]
public sealed class CanonicalBefore2
{
    public T Before<T>(T request, CancellationToken token) where T : IWork
    {
        Work.Enter(request, 2);
        return request;
    }
}

[Middleware]
public sealed class CanonicalBefore3
{
    public T Before<T>(T request, CancellationToken token) where T : IWork
    {
        Work.Enter(request, 3);
        return request;
    }
}

[Middleware]
public sealed class CanonicalBefore4
{
    public T Before<T>(T request, CancellationToken token) where T : IWork
    {
        Work.Enter(request, 4);
        return request;
    }
}

[Middleware]
public sealed class CanonicalBefore5
{
    public T Before<T>(T request, CancellationToken token) where T : IWork
    {
        Work.Enter(request, 5);
        return request;
    }
}
