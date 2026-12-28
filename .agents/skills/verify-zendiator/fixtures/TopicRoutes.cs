using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.PubSub;

namespace TopicRoutes;

public static class Host
{
    public static void Add(IServiceCollection services)
    {
        services.AddSingleton(new Factor(2));
        services.AddZendiator<EchoHandler>(c => c.AddHandler<EchoHandler>());
        services.AddZendiator(c =>
        {
            c.AddModule<Module>();
            c.UsePubSub();
        });
    }
}

[ZendiatorModule]
public sealed class Module
{
    public static void Configure(ZendiatorConfiguration c)
    {
        c.AddHandler<Reader>();
        c.AddHandler<OuterHandler>();
        c.AddHandler<Observer>();
    }
}

public readonly ref struct Echo(int input) : ISyncRequest<int>
{
    public int Input => input;
}

[Handler]
public sealed class EchoHandler : ISyncRequestHandler<Echo, int>
{
    public int Handle(scoped Echo request, CancellationToken token) => request.Input;
}

public sealed record Factor(int Value);
public sealed record Read(int Input) : IRequest<int>;
public sealed record Outer(int Input) : IRequest<int>;
public sealed record Notice(List<string> Trace) : INotification;

[Handler(Lifetime = ServiceLifetime.Transient)]
public sealed class Reader(Factor factor) : IRequestHandler<Read, int>
{
    public ValueTask<int> HandleAsync(Read request, CancellationToken cancellationToken) => new(request.Input * factor.Value);
}

[Handler]
public sealed class OuterHandler(IZendiator mediator, Generated.EchoHandler.IZendiator echo, ISubscriber<Notice> subscriber)
    : IRequestHandler<Outer, int>
{
    public async ValueTask<int> HandleAsync(Outer request, CancellationToken cancellationToken)
    {
        using var subscription = subscriber.Subscribe(n => n.Trace.Add("dynamic"));
        await mediator.PublishAsync(new Notice([]), cancellationToken);
        var value = await mediator.SendAsync(new Read(request.Input), cancellationToken);
        return echo.Send(new Echo(value), cancellationToken);
    }
}

[Handler]
public sealed class Observer : ISyncNotificationHandler<Notice>
{
    public void Handle(in Notice notification, CancellationToken cancellationToken) => notification.Trace.Add("static");
}
