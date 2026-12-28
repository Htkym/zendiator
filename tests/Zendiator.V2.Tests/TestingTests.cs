using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator.PubSub;
using Zendiator;
using Zendiator.Testing;

namespace Routes;

public sealed record Nested(int Value) : IRequest<int>;
public sealed record Root(int Value) : IRequest<int>;

[Handler]
public sealed class RootHandler(TestMediator sender) : IRequestHandler<Root, int>
{
    public ValueTask<int> HandleAsync(Root request, CancellationToken token) =>
        sender.SendAsync(new Nested(request.Value + 1), token);
}

[Middleware]
public sealed class Scale(int factor)
{
    public int After(Root request, int result) => result * factor;
}

public class TestingTests
{
    [Handler]
    public sealed class Production<T>(IZendiator mediator, IPublisher<int> publisher) : IRequestHandler<Root, int>
    {
        public async ValueTask<int> HandleAsync(Root request, CancellationToken token)
        {
            var first = await mediator.SendAsync(new Query(request.Value), token);
            var result = mediator.Send(new Other(first), token);
            await publisher.PublishAsync(result, token);
            return result;
        }
    }

    [Handler]
    public sealed class Named<T>(Generated.App.IZendiator mediator) : IRequestHandler<Root, int>
    {
        public async ValueTask<int> HandleAsync(Root request, CancellationToken token)
        {
            var placed = new Placed([]);
            await mediator.PublishAsync(placed, token);
            var sum = placed.Trace.Count;
            await foreach (var value in mediator.StreamAsync(new Range(request.Value), token))
                sum += value;
            return sum;
        }
    }

    [Fact]
    public async Task A_named_proxy_routes_streams_and_notifications_through_the_spy()
    {
        var spy = new ZendiatorSpy();
        spy.ReplacePublishAsync<Placed>((n, _) =>
        {
            n.Trace.Add("handled");
            return default;
        });
        spy.ReplaceStream<Range, int>((_, ct) => new Numbers().Handle(new Range(3), ct));
        var mediator = ZendiatorTest.Create<Named<int>>(spy: spy);
        Assert.Equal(4, await mediator.SendAsync(new Root(7), TestContext.Current.CancellationToken));
        Assert.Equal(3, spy.Calls.Count);
    }

    [Fact]
    public async Task Production_dependency_uses_spy_then_real_routes_and_forwards_dynamic_messages()
    {
        var services = new ServiceCollection();
        services.AddZendiatorPubSub();
        await using var provider = services.BuildServiceProvider(true);
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var spy = new ZendiatorSpy();
        var received = new ZendiatorSpy();
        using var subscription = received.Observe(sp.GetRequiredService<ISubscriber<int>>());
        spy.Replace<Query, int>((query, _) => new(query.Value + 1));
        var mediator = ZendiatorTest.Create<Production<int>>(spy: spy, services: [sp.GetRequiredService<IPublisher<int>>()]);
        var result = await mediator.SendAsync(new Root(13), TestContext.Current.CancellationToken);
        Assert.Equal(42, result);
        Assert.Equal([new Root(13), new Query(13), new Other(14), 42], spy.Calls);
        Assert.Equal([42], received.Calls);
    }

    [Fact]
    public async Task Typed_tests_drive_sync_notifications_and_streams_with_and_without_replacements()
    {
        var token = TestContext.Current.CancellationToken;
        var spy = new ZendiatorSpy();
        var sync = ZendiatorTest.Create<Double>(spy: spy);
        Assert.Equal(6, sync.Send(new Query(3), token));
        spy.ReplaceSync<Query, int>((q, _) => q.Value + 1);
        Assert.Equal(4, sync.Send(new Query(3), token));
        var notification = ZendiatorTest.Create<Audit>(spy: spy);
        var placed = new Placed([]);
        notification.Publish(placed, token);
        await notification.PublishAsync(placed, token);
        spy.ReplacePublish<Placed>((n, _) => n.Trace.Add("sync"));
        spy.ReplacePublishAsync<Placed>((n, _) =>
        {
            n.Trace.Add("async");
            return default;
        });
        notification.Publish(placed, token);
        await notification.PublishAsync(placed, token);
        Assert.Equal(["audit", "audit", "sync", "async"], placed.Trace);
        var streams = ZendiatorTest.Create<Numbers>(spy: spy);
        var values = new List<int>();
        await foreach (var value in streams.StreamAsync(new Range(2), token))
            values.Add(value);
        spy.ReplaceStream<Range, int>((_, ct) => new Numbers().Handle(new Range(1), ct));
        await foreach (var value in streams.StreamAsync(new Range(2), token))
            values.Add(value);
        Assert.Equal([0, 1, 0], values);
        Assert.Equal(8, spy.Calls.Count);
    }

    [Fact]
    public async Task Supplied_middleware_wraps_the_real_handler_and_spy_replaces_only_its_subrequest()
    {
        var spy = new ZendiatorSpy();
        spy.Replace<Nested, int>((n, t) => new(n.Value * 3));
        var mediator = ZendiatorTest.Create<RootHandler>(middlewares: [new Scale(2)], spy: spy);
        var result = await mediator.SendAsync(new Root(6), TestContext.Current.CancellationToken);
        Assert.Equal(42, result);
        Assert.Equal([new Root(6), new Nested(7)], spy.Calls);
    }
}
