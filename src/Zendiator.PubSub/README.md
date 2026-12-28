# Zendiator.PubSub 2.1

Use typed topics to send progress updates between services in the same .NET process. Each dependency injection scope has its own topics by default.

## Subscribe to one job

In a .NET 10 or .NET 11 console project, add the packages.

```sh
dotnet add package Zendiator.PubSub --version 2.1.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.12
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

- Keep the subscription handle and dispose it to stop receiving messages.
- Enable replay on the topic and on each subscription that needs the latest value.
- For asynchronous handlers, call `SubscribeAsync`. For a bounded stream, call `StreamAsync`.
- To share a topic across scopes, select `ServiceLifetime.Singleton`. Disposing a child scope still removes its subscriptions.
- To forward Zendiator notifications, reference `Zendiator` directly and call `UsePubSub()` inside `AddZendiator`.

See [Pub/Sub](https://github.com/Htkym/zendiator/blob/main/docs/pubsub.md) for delivery strategies, overflow policies, and Native AOT registration.
