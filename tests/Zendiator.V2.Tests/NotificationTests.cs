using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Routes;

public interface IAudited : INotification
{
    List<string> Trace
    {
        get;
    }
}

public abstract record Event(List<string> Trace) : IAudited;

[Notification(Strategy = PublishStrategy.SequentialContinueAndAggregate)]
public sealed record Placed(List<string> Trace, Exception? Failure = null) : Event(Trace);

public sealed record Shipped(List<string> Trace) : Event(Trace);
public union Events(Placed, Shipped);

[Handler, HandlerOrder(-1)]
public sealed class Specific : INotificationHandler<Placed>
{
    public ValueTask HandleAsync(Placed notification, CancellationToken cancellationToken)
    {
        notification.Trace.Add("specific");
        if (notification.Failure != null)
            throw notification.Failure;
        return default;
    }
}

[Handler, HandlerOrder(1)]
public sealed class Audit : ISyncNotificationHandler<IAudited>
{
    public void Handle(in IAudited notification, CancellationToken token) => notification.Trace.Add("audit");
}

[Handler]
public sealed class Base : INotificationHandler<Event>
{
    public async ValueTask HandleAsync(Event notification, CancellationToken token)
    {
        await Task.Yield();
        notification.Trace.Add("base");
    }
}

public sealed record Gate(TaskCompletionSource First, TaskCompletionSource Second, TaskCompletionSource Release) : INotification;

[Handler]
public sealed class First : INotificationHandler<Gate>
{
    public ValueTask HandleAsync(Gate notification, CancellationToken token)
    {
        notification.First.SetResult();
        return new(notification.Release.Task);
    }
}

[Handler]
public sealed class Second : INotificationHandler<Gate>
{
    public ValueTask HandleAsync(Gate notification, CancellationToken token)
    {
        notification.Second.SetResult();
        return new(notification.Release.Task);
    }
}

[ZendiatorComposition]
public sealed class Notices;

[Middleware]
public sealed class Observe
{
    public void Before<T>(in T notification) where T : IAudited => notification.Trace.Add("before");
    public void Finally<T>(in T notification, Exception? error) where T : IAudited =>
        notification.Trace.Add(error == null ? "done" : "error");
}

public sealed class Filtered;

public class NotificationTests
{
    private static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Notices>(c =>
        {
            c.ScanHandlers<Notices>();
            c.NotificationUnion<Events>();
            c.UseMiddleware<Observe>(when: static r => r.IsAssignableTo<IAudited>());
            c.PublishStrategy = PublishStrategy.SequentialStopOnFirstError;
        });
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public async Task Union_and_hierarchy_follow_declared_order_and_strategy_precedence()
    {
        await using var provider = Build();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Notices.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        List<string> trace = [];
        await mediator.PublishAsync(new Events(new Placed(trace)), token);
        Assert.Equal(["before", "specific", "base", "audit", "done"], trace);
        trace.Clear();
        var shipped = new Shipped(trace);
        mediator.Publish<Shipped>(in shipped, token);
        Assert.Equal(["before", "audit", "done"], trace);
        trace.Clear();
        var error = new InvalidOperationException();
        var aggregate = await Assert.ThrowsAsync<AggregateException>(async () => await mediator.PublishAsync(new Placed(trace, error), token));
        Assert.Same(error, Assert.Single(aggregate.InnerExceptions));
        Assert.Equal(["before", "specific", "base", "audit", "error"], trace);
        trace.Clear();
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await mediator.PublishAsync(new Placed(trace, error), token, PublishStrategy.SequentialStopOnFirstError));
        Assert.Same(error, thrown);
        Assert.Equal(["before", "specific", "error"], trace);
    }

    [Fact]
    public async Task Selecting_only_abstract_subscriptions_keeps_the_concrete_event_and_union_routes()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Filtered>(c =>
        {
            c.AddHandler<Audit>();
            c.AddHandler<Base>();
            c.NotificationUnion<Events>();
            c.UseMiddleware<Observe>();
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var mediator = provider.GetRequiredService<Generated.Filtered.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        var trace = new List<string>();
        await mediator.PublishAsync(new Placed(trace), token);
        Assert.Equal(["before", "base", "audit", "done"], trace);
        trace.Clear();
        mediator.Publish(new Events(new Shipped(trace)), token);
        Assert.Equal(["before", "audit", "done"], trace);
    }

    [Fact]
    public async Task Parallel_subscribers_start_before_either_completes()
    {
        await using var provider = Build();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Notices.IZendiator>();
        var gate = new Gate(new(), new(), new());
        var pending = mediator.PublishAsync(gate, TestContext.Current.CancellationToken, PublishStrategy.ParallelWhenAll);
        Assert.True(gate.First.Task.IsCompleted && gate.Second.Task.IsCompleted);
        Assert.False(pending.IsCompleted);
        gate.Release.SetResult();
        await pending;
    }
}
