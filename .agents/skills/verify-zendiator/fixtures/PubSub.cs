using Microsoft.Extensions.DependencyInjection;
using TopicRoutes;
using Zendiator;
using Zendiator.PubSub;
using Zendiator.Testing;

var services = new ServiceCollection();
Host.Add(services);
services.AddZendiatorPubSub(o => o.AddTopic<Notice>(ServiceLifetime.Singleton, replayLatest: true));
await using var provider = services.BuildServiceProvider(validateScopes: true);
var observer = provider.GetRequiredService<ISubscriber<Notice>>();
var notice = new Notice([]);
await using (var scope = provider.CreateAsyncScope())
{
    var sp = scope.ServiceProvider;
    var mediator = sp.GetRequiredService<IZendiator>();
    await mediator.PublishAsync(notice);
    _ = sp.GetRequiredService<ISubscriber<Notice>>().Subscribe(n => n.Trace.Add("dynamic"), replayLatest: true);
    await mediator.PublishAsync(notice);
    if (notice.Trace is not ["static", "dynamic", "static", "dynamic"] || observer.SubscriberCount != 1)
        throw new InvalidOperationException("Missing ordered delivery or replay.");
    var source = sp.GetRequiredService<ISubscriber<int, long>>();
    var publisher = sp.GetRequiredService<IPublisher<int, long>>();
    await using (var cursor = source.StreamAsync(7).GetAsyncEnumerator())
    {
        await publisher.PublishAsync(6, 0);
        await publisher.PublishAsync(7, 42);
        if (!await cursor.MoveNextAsync() || cursor.Current != 42)
            throw new InvalidOperationException("Wrong key or value.");
    }
    if (source.TotalSubscriberCount != 0)
        throw new InvalidOperationException("Stream remained subscribed.");
}
if (observer.SubscriberCount != 0)
    throw new InvalidOperationException("Singleton subscription outlived the child scope.");
var spy = new ZendiatorSpy();
var test = ZendiatorTest.Create<OuterHandler>(spy: spy, services: [new Factor(2)]);
if (await test.SendAsync(new Outer(21)) != 42 || spy.Calls is not [Outer(21), Notice { Trace: ["static", "dynamic"] }, Read(21)])
    throw new InvalidOperationException("External mediator fallback failed.");
spy.Replace<Read, int>((read, _) => new(read.Input + 1));
if (await test.SendAsync(new Outer(41)) != 42)
    throw new InvalidOperationException("External spy failed.");
Console.WriteLine("PUBSUB_OK bridge replay scope stream external-spy");
