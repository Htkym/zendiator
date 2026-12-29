# Subscribe to in-process events

[日本語](pubsub.ja.md) · [Static notifications](pipelines.md#publish-an-event) · [HTTP endpoints](aspnetcore.md)

Use `Zendiator.PubSub` for listeners that join and leave at runtime. A topic belongs to one process. Messages disappear on restart. For durable work, connect [an outbox sink](pipelines.md#deliver-follow-up-messages) to your own persistence layer.

## Subscribe to one job

Create a .NET 10 or .NET 11 console project with C# 14 or later. Install the packages and replace `Program.cs`.

```sh
dotnet add package Zendiator --version 2.2.0
dotnet add package Zendiator.PubSub --version 2.2.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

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

The subscriber prints `25%` immediately and `75%` on the next matching publication. The key `import` selects another topic.

## Choose a contract

| Delivery | Publisher | Subscriber |
| --- | --- | --- |
| Asynchronous | `IPublisher<T>.PublishAsync` | `ISubscriber<T>.Subscribe`, `SubscribeAsync` or `StreamAsync` |
| Synchronous | `ISyncPublisher<T>.Publish` | `ISyncSubscriber<T>.Subscribe` |

For an unkeyed topic, use `await publisher.PublishAsync(message)`. This overload returns a `PublishOperation` that converts implicitly to `ValueTask`. Await it once, or call `AsTask()` once and share the returned task. Pass a cancellation token or a strategy to use the `ValueTask` overload. A custom publisher only needs to implement that overload.

For a keyed topic, use `<TKey, T>` and pass the key first. The key must be non-null. Sync and async topics have separate listeners. Use `AddTopic`, `AddKeyedTopic`, `AddSyncTopic` or `AddSyncKeyedTopic` for explicit registration. The generator also registers closed topic interfaces referenced by the calling project. Register types used only by other assemblies explicitly for Native AOT.

Keep the returned `PubSubSubscription`. A copied handle refers to the same subscription. Disposing it twice is safe. ZEN2030 warns when a statement loses the handle. If the block owns the subscription, [Zendiator.CodeFixes](../src/Zendiator.CodeFixes/README.md) can add `using var`. Use `_ =` only when scope cleanup is intentional.

## Bound the lifetime and queue

- A scoped topic isolates requests or Blazor circuits. A singleton shares messages across scopes. Authorize users before granting access to a shared key. Child-scope disposal removes subscriptions created through that scope, including subscriptions to a singleton.
- Enable `replayLatest` on both sides to receive the last matching value. Replay stores one value per key until the topic is disposed. Without replay, removing the last subscriber also releases that key. Asking for replay on an unconfigured topic throws `InvalidOperationException`.
- The optional filter receives `in T`. The publisher invokes callbacks outside the subscription lock. Unsubscribing skips callbacks that have yet to start. A running callback can finish. Asynchronous initial replay starts immediately. If it fails after suspension, the subscription deactivates.
- Each enumerator owns a bounded channel. Pass a cancellation token or dispose the enumerator to release its subscription. Capacity zero selects 64 items. Negative capacity is invalid.

| `PubSubOverflowPolicy` | When the queue fills |
| --- | --- |
| `Wait` (default) | The publisher waits for space. |
| `DropOldest` | The newest item replaces the oldest one. |
| `DropWrite` | The channel drops the incoming item. |
| `FailSubscriber` | The subscription ends. After buffered items, the reader sees `PubSubOverflowException`. |

## Forward static notifications

For an `OrderPlaced : INotification` event, register the bridge in the composition that publishes it.

```csharp
services.AddZendiatorPubSub(o => o.AddTopic<OrderPlaced>(ServiceLifetime.Singleton));
services.AddZendiator(c =>
{
    c.AddNotification<OrderPlaced>();
    c.UsePubSub();
});
```

Static handlers run first. After successful completion, `PublishAsync` forwards to the async topic and `Publish` forwards to its sync counterpart. The selected strategy travels with the message. Publishing directly to a topic bypasses static handlers.

`SequentialStopOnFirstError` stops at the first failure. `SequentialContinueAndAggregate` completes the sequence and reports all errors. `ParallelWhenAll` starts asynchronous callbacks before awaiting them. Synchronous callbacks run inline. Set `EnableTelemetry` or enable `UseOpenTelemetry()` for the bridge to measure `zendiator.pubsub.subscriptions` and `zendiator.pubsub.published` on the `Zendiator` meter.

## Connect a topic to SSE

Add `Zendiator.AspNetCore`. Register `services.AddZendiatorPubSub(o => o.AddKeyedTopic<int, int>(ServiceLifetime.Singleton))` for a publisher outside the HTTP request. Call `services.AddZendiator()` and `app.MapZendiatorEndpoints()`. Include `int` in the JSON context for Native AOT.

```csharp
[MapSse("/jobs/{id}/events", EventType = "progress")]
public sealed record Watch(int Id) : IStreamRequest<int>;

[Handler]
public sealed class ProgressFeed(ISubscriber<int, int> topics) : IStreamHandler<Watch, int>
{
    public IAsyncEnumerable<int> Handle(Watch request, CancellationToken token) =>
        topics.StreamAsync(request.Id, cancellationToken: token);
}
```

A client connected to `/jobs/7/events` receives an event when a publisher calls `await publisher.PublishAsync(7, 42)`. Disconnecting cancels the read and releases its subscription. See the [ASP.NET Core guide](aspnetcore.md) for endpoint configuration.
