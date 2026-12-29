# Zendiator 2.2 middleware, notifications and tests

[日本語](pipelines.ja.md) · [Registration](dispatch.md) · [Streams](streaming.md) · [Response unions](unions.md)

## Select middleware

This console app uses the [same packages as the first request](getting-started.md). It prints `42`. A registration predicate selects invoices. `Adjust` changes 20 to 21 before the handler runs. The message attribute supplies the factor for `Multiply`, which doubles the result.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c =>
    c.UseMiddleware<Adjust>(when: static route => route.IsAssignableTo<IInvoice>()));
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new ReadInvoice(20)));

public interface IInvoice;

[Scale(2)]
public sealed record ReadInvoice(int Number) : IRequest<int>, IInvoice;

[Handler]
public sealed class Read : IRequestHandler<ReadInvoice, int>
{
    public ValueTask<int> HandleAsync(ReadInvoice request, CancellationToken token)
        => new(request.Number);
}

[Middleware]
public sealed class Adjust
{
    public ReadInvoice Before(ReadInvoice request) => request with { Number = request.Number + 1 };
}

[Middleware(typeof(Multiply))]
public sealed class ScaleAttribute(int factor) : Attribute
{
    public int Factor { get; } = factor;
}

[Middleware]
public sealed class Multiply
{
    public int After(ReadInvoice request, int result, ScaleAttribute settings)
        => result * settings.Factor;
}
```

In an editor that shows XML documentation, hover over `SendAsync` in this example. Follow the links from `Adjust` and `Multiply` to `Read.HandleAsync`. The generated overloads on both `IZendiator` and `Mediator` show the selected stages, handler methods, `Cascaded` destinations and optimizations. For an explicit interface implementation, use the links to the implementing class and the interface method.

To compare all routes, enable the [execution plan](diagnostics/configuration.md#execution-plan) and open `obj/ZendiatorPlan.md`. The table and diagram show HTTP status codes and follow-up deliveries.

The generator evaluates `IsAssignableTo<T>()` at build time and checks generic constraints. For a generic stage, register `c.AddOpenMiddleware(typeof(Timing<,>))`. The type arguments are the request and result. A one-argument stage takes the request type.

For a stage without settings, use `[UseMiddleware<Audit>]` on a message or handler. Custom attribute constructor arguments and named constants become generated initializers. Treat the attribute as read-only because the route reuses it.

## Callback order and state

Entry order is composition, message, then handler. Exit order is the reverse. A message-level stage surrounds the entire publication. A subscriber-level stage surrounds only that subscription.

| Callback | Contract |
| --- | --- |
| `Before` | Inspect the request. Return a replacement request, a state value or a [validation outcome](unions.md). |
| `After` | Run after success. Accept the result and optionally return a replacement. |
| `OnError` | Observe a failure. The original exception propagates unless a callback throws a replacement. |
| `Finally` | Run on exit. Accept `Exception?` or `SendExitInfo` to distinguish success from failure. |
| `Accept` and `Map` | Filter or transform [stream items](streaming.md) from the innermost stage out. |

On asynchronous routes use `BeforeAsync`, `AfterAsync`, `OnErrorAsync` or `FinallyAsync` for work that suspends. Synchronous callbacks also work on asynchronous routes. Synchronous routes require synchronous callbacks.

When several stages replace a request, each exit callback receives the value its own stage forwarded. Mutating an object in place remains visible to other stages. The pipeline checks a cancellable token after each successful `Before` that continues dispatch.

To share state across callbacks, return a distinct type from `Before` and accept it in an exit callback. If acquisition fails, callbacks that accept state must tolerate its default value. The pipeline disposes acquired state after `Finally`, including on failure. Asynchronous routes prefer `DisposeAsync` when both disposal methods exist. A cleanup exception can replace an earlier failure.

## Cache a result or retry a call

Use `IMiddleware<TRequest, TResponse>` when a stage decides whether to run the remaining pipeline. For the invoice example, register a dictionary as `IReadOnlyDictionary<int, int>` and select `ReadCache` with `[UseMiddleware<ReadCache>]` on `Read`. The key is the adjusted invoice number.

```csharp
[Middleware]
public sealed class ReadCache(IReadOnlyDictionary<int, int> values)
    : IMiddleware<ReadInvoice, int>
{
    public ValueTask<int> InvokeAsync<TNext>(ReadInvoice request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<ReadInvoice, int>
        => values.TryGetValue(request.Number, out var value)
            ? new(value)
            : next.InvokeAsync(request, token);
}
```

A hit skips the handler. The outer `Multiply` callback still runs. For a retry, consume the previous `ValueTask` once and call `next.InvokeAsync` again with the token. Retry only operations that are safe to repeat. Synchronous handlers use `ISyncMiddleware` and `ISyncContinuation`. [ComposedApp](../samples/Zendiator.Sample.ComposedApp/Program.cs) combines caching and retry.

## Publish an event

Use `PublishAsync` to reach synchronous and asynchronous subscribers. `Publish` calls synchronous subscribers. If an event has only asynchronous subscribers, use `PublishAsync`.

This .NET 11 and C# 15 example prints `Audit 42`, `Send 42` and `Audit 43`. A subscription to the base event also receives its derived events. An interface subscription works the same way.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.NotificationUnion<Events>());
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

Events placed = new Placed(42);
await mediator.PublishAsync(placed);
mediator.Publish(new Shipped(43));

public abstract record OrderEvent(int Id) : INotification;
[Notification(Strategy = PublishStrategy.SequentialContinueAndAggregate)]
public sealed record Placed(int Id) : OrderEvent(Id);
public sealed record Shipped(int Id) : OrderEvent(Id);
public union Events(Placed, Shipped);

[Handler, HandlerOrder(-1)]
public sealed class Audit : ISyncNotificationHandler<OrderEvent>
{
    public void Handle(in OrderEvent notification, CancellationToken token)
        => Console.WriteLine($"Audit {notification.Id}");
}

[Handler]
public sealed class Receipt : INotificationHandler<Placed>
{
    public ValueTask HandleAsync(Placed notification, CancellationToken token)
    {
        Console.WriteLine($"Send {notification.Id}");
        return default;
    }
}
```

Publish a concrete event or a registered union case to select its route. A generic caller can use `Publish<TNotification>(in notification)` with `where TNotification : INotification`. Use the registered event type for `TNotification`.

Lower `HandlerOrder` values start first. Ties use the fully qualified handler type name. The call's `strategy:` argument overrides `[Notification(Strategy = ...)]`, which overrides `c.PublishStrategy`.

| Strategy | What happens when a subscriber fails |
| --- | --- |
| `SequentialStopOnFirstError` | The default. Stop and propagate the first failure. |
| `SequentialContinueAndAggregate` | Invoke the remaining subscribers in order and report failures in an `AggregateException`. |
| `ParallelWhenAll` | Start subscribers in order, await all pending operations and aggregate failures. Synchronous work runs inline. |

Parallel subscribers share the current scope. If two subscribers use the same scoped `DbContext`, choose a sequential strategy. [ZEN2015](diagnostics/configuration.md#lifetime-checks) warns about shared scoped services on statically configured parallel routes. A per-call `strategy:` override needs a separate review. See the [order, failure and concurrency tests](../tests/Zendiator.V2.Tests/NotificationTests.cs).

## Test a handler

The [Zendiator.Testing example](../src/Zendiator.Testing/README.md) runs the generated route without building a DI container. Pass middleware as a collection expression to `ZendiatorTest.Create<THandler>`. Use `ZendiatorSpy.Replace` to supply a nested response and `spy.Calls` to inspect order.

Use an application scope to test DI resolution and disposal. Inspect the [execution plan](diagnostics/configuration.md#execution-plan) for route order or [enable telemetry](aspnetcore.md#collect-traces-metrics-and-logs) to observe a running service.

## Inject a callback dependency

After the request, a callback may take services such as `Before(Invoice request, IClock clock, IAudit? audit)`. The generator binds tokens, errors, exit information, attribute settings, results and state first. It resolves other service parameters from the active scope. Nullable references allow a missing registration. Unmatched primitives are invalid. Use [route predicates](dispatch.md#reuse-a-registration-module) to select messages.

A `sync-split` route checks each asynchronous entry and handler for synchronous completion. A suspended operation transfers cleanup to one pooled continuation. Asynchronous exit callbacks and async-disposable state use a single async method.

## Deliver follow-up messages

A static handler can return an envelope directly or in a `Task` or `ValueTask`. The caller receives just the response. The following `SendAsync` route returns `ValueTask<int>`.

```csharp
public sealed record Saved(int Id) : INotification;
public sealed record Save(int Id) : IRequest<int>
{
    [Handler]
    public static ValueTask<Cascaded<int, Saved>> HandleAsync(Save request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new(new Cascaded<int, Saved>(request.Id, new Saved(request.Id)));
    }
}
```

Use `Cascaded<TResponse,TFirst,TSecond>` for two messages. A null message is skipped. To omit a struct, use a nullable struct type argument.

| Message contract | Delivery |
| --- | --- |
| Base marked `[GenerateRequestJsonPolymorphism]` | On async routes, await the optional `IOutboxSink.EnqueueAsync<TMessage>` immediately after the handler, before transaction commit. |
| `INotification` | After the outer pipeline succeeds, publish to static handlers and optionally [dynamic subscribers](pubsub.md). |
| `IRequest` or `ISyncRequest` | Send to the matching registered route after success. An async request requires an async parent. |
| Other type | Enable `UsePubSub()` to publish directly to the corresponding async or sync topic. |

For example, a transaction middleware can commit after the handler queues an outbox message and before a notification reaches its subscribers. Supply your own transaction and durable sink. If a post-commit subscriber fails, the original transaction has already committed. Make follow-up work idempotent. See [ordering tests](../tests/Zendiator.V2.Tests/CascadingTests.cs).

## Add validation or mapping

Use [ZenValidation.Zendiator](https://www.nuget.org/packages/ZenValidation.Zendiator) for request validation and [ZenMapper.Zendiator](https://www.nuget.org/packages/ZenMapper.Zendiator) to map responses or stream items. To validate a dynamic topic before delivery, use [ZenValidation.Zendiator.PubSub](https://www.nuget.org/packages/ZenValidation.Zendiator.PubSub). Check each adapter's version requirements before installing it.

## Test a production handler

`ZendiatorTest.Create<THandler>` supplies a proxy for a constructor that accepts the generated `IZendiator`. A spy sees the call first. Requests without replacements reach the actual generated mediator. Use `ReplaceSync`, `ReplacePublish`, `ReplacePublishAsync` and `ReplaceStream` alongside `Replace`. With Pub/Sub referenced, `spy.Publisher<T>()` records messages and `spy.Observe(subscriber)` records deliveries until you dispose the subscription. See [the tests](../tests/Zendiator.V2.Tests/TestingTests.cs).
