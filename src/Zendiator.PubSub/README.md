# Zendiator.PubSub 2.2

Use typed topics to send progress updates between services in the same .NET process. Each dependency injection scope has its own topics by default.

Use the latest value to bring a new subscriber up to date, then stream changes by key. [Send progress to a browser with SSE](https://github.com/Htkym/zendiator/blob/main/docs/pubsub.md#connect-a-topic-to-sse).

In the [2.1 benchmarks](https://github.com/Htkym/zendiator/blob/v2.1.0/benchmarks/README.md), publishing to 16 subscribers that completed synchronously allocated **0 B per publish** on .NET 10 and .NET 11.

## Subscribe to one job

In a .NET 10 or .NET 11 console project, add the packages.

```sh
dotnet add package Zendiator.PubSub --version 2.2.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

Replace `Program.cs` with this example. Both services resolve from the same scope.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.PubSub;

var services = new ServiceCollection();
services.AddZendiatorPubSub(o => o.AddKeyedTopic<string, int>(replayLatest: true));
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var publisher = scope.ServiceProvider.GetRequiredService<IPublisher<string, int>>();
var subscriber = scope.ServiceProvider.GetRequiredService<ISubscriber<string, int>>();

await publisher.PublishAsync("export", 25);
using var subscription = subscriber.Subscribe("export", percent => Console.WriteLine($"{percent}%"), replayLatest: true);
await publisher.PublishAsync("import", 50);
await publisher.PublishAsync("export", 75);
```

Run `dotnet run`. The subscriber prints `25%` from the retained value, then `75%` from the next matching publication.

- On an unkeyed topic, `await publisher.PublishAsync(message)` uses a `PublishOperation` that converts to `ValueTask`. Await it once. Use the overload with a cancellation token to cancel delivery.
- Keep the subscription handle and dispose it to stop receiving messages.
- Enable replay on the topic and on each subscription that needs the latest value.
- For asynchronous handlers, call `SubscribeAsync`. For a bounded stream, call `StreamAsync`.
- To share a topic across scopes, select `ServiceLifetime.Singleton`. Disposing a child scope still removes its subscriptions.
- To forward Zendiator notifications, reference `Zendiator` directly and call `UsePubSub()` inside `AddZendiator`.

Use [ZenValidation.Zendiator.PubSub](https://www.nuget.org/packages/ZenValidation.Zendiator.PubSub) to validate a message before publishing. For browser updates, [connect a keyed topic to SSE](https://github.com/Htkym/zendiator/blob/main/docs/pubsub.md#connect-a-topic-to-sse).

See [Pub/Sub](https://github.com/Htkym/zendiator/blob/main/docs/pubsub.md) for delivery strategies, overflow policies, and Native AOT registration.
