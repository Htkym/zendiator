# Build and test a pipeline

[Registration guide](getting-started.md) · [Streaming](streaming.md) · [Migration](upgrading.md)

A route starts with the middleware selected by the composition, followed by middleware on the request and then on the handler. Each stage can inspect or transform the request on the way in and the result on the way out. For a notification, middleware on a subscriber wraps that subscription. Middleware on the event wraps the whole publication.

## Select requests

Use a predicate for a group of requests. This one attaches `Audit` to every concrete event that implements `IAudited`.

```csharp
services.AddZendiator<Notices>(c =>
{
    c.ScanHandlers<Notices>();
    c.UseMiddleware<Audit>(when: static r => r.IsAssignableTo<IAudited>());
    c.NotificationUnion<Events>();
    c.PublishStrategy = PublishStrategy.SequentialStopOnFirstError;
});
```

The generator evaluates `IsAssignableTo<T>()` during the build. Use a generic constraint to limit a callback further. For example, `Before<T>(in T request) where T : IAudited` also works across synchronous sends, asynchronous sends, streams and publications.

For a single request or handler, apply `[UseMiddleware<Audit>]`. To pass configuration, mark a custom attribute with the middleware type and accept the attribute in the callback.

```csharp
[Middleware(typeof(Journal))]
public sealed class JournalAttribute(int code) : Attribute
{
    public int Code { get; } = code;
    public string? Scope { get; set; }
}

[Journal(7, Scope = "billing")]
public sealed record ReadInvoice(int Number) : IRequest<int>;

[Middleware]
public sealed class Journal
{
    public long Before(in ReadInvoice request, JournalAttribute settings)
    {
        Console.WriteLine($"{settings.Scope} {settings.Code} reading {request.Number}");
        return System.Diagnostics.Stopwatch.GetTimestamp();
    }

    public void Finally(in ReadInvoice request, long started, Exception? error)
        => Console.WriteLine(System.Diagnostics.Stopwatch.GetElapsedTime(started));
}
```

Constructor arguments and named constants become generated initializers. Treat the configuration as read-only. A route reuses it across requests.

## Share state and control the next call

| Callback | When it runs |
| --- | --- |
| `Before` | On entry. Return a replacement request, a separate state value or a validation outcome. |
| `After` | On success. Accept the result and optionally return its replacement. |
| `OnError` | On failure. The exception continues to the enclosing stage unless a callback replaces it. |
| `Finally` | On exit. A nullable exception indicates how the stage finished. |

Use the corresponding `Async` suffix for callbacks returning a task. A synchronous route needs synchronous callbacks. Exit callbacks run from the inner stage to the outer stage. When several stages replace the request, each exit callback receives the value its own stage passed on. If a stage changes a mutable object in place, other stages still see that change. The pipeline checks cancellation after each successful Before callback. The pipeline releases each acquired disposable state after its stage exits, including on exceptions. An asynchronous route prefers asynchronous disposal when both forms are available. If acquisition itself fails, a callback receiving state must tolerate its default value.

For validation, return a nullable error or `UnionOutcome<TError>` from `Before`. A present error constructs the response union and skips the later stages and handler. A missing case produces `ZEN2010`. Returning a cached reference case can avoid allocation. A varying value case needs [inline storage](release/known-limitations.md#dispatch-and-unions) to avoid boxing.

Use `IMiddleware<TRequest,TResponse>` when the stage must decide whether or how often to call the rest of the pipeline. A cache can skip the continuation on a hit. A retry policy can call it again after consuming the previous operation. Only retry work that is safe to repeat.

```csharp
public sealed class ReadCache(IReadOnlyDictionary<int, int> balances)
    : IMiddleware<ReadInvoice, int>
{
    public ValueTask<int> InvokeAsync<TNext>(ReadInvoice request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<ReadInvoice, int>
        => balances.TryGetValue(request.Number, out var amount)
            ? new(amount)
            : next.InvokeAsync(request, token);
}
```

Use `ISyncMiddleware` and `ISyncContinuation` for synchronous requests. See the [composed sample](../samples/Zendiator.Sample.ComposedApp/) for retry, caching and streams.

## Publish an event

```csharp
public interface IAudited : INotification;
public abstract record DomainEvent : IAudited;

[Notification(Strategy = PublishStrategy.SequentialContinueAndAggregate)]
public sealed record Placed(int Number) : DomainEvent;

public sealed record Shipped(int Number) : DomainEvent;
public union Events(Placed, Shipped);
```

Publishing a `Placed` value reaches subscriptions for `Placed`, `DomainEvent` and `IAudited` in the generated order. Use `[HandlerOrder(-1)]` to run a subscriber before subscribers with the default order. Publish the concrete type or a registered union case to select the concrete route.

`Publish(in notification)` invokes synchronous subscribers. A generic caller can use `Publish<TNotification>(in notification)` with `where TNotification : INotification`. Use the registered event type for the type argument. `PublishAsync` includes both synchronous and asynchronous subscribers. The call's strategy overrides the event attribute, which overrides the composition setting.

| Strategy | Failure and completion |
| --- | --- |
| `SequentialStopOnFirstError` | The default. Stop at the first failure. |
| `SequentialContinueAndAggregate` | Visit every subscriber in order, then report failures in an `AggregateException`. |
| `ParallelWhenAll` | Start each subscriber before waiting for pending asynchronous operations. Wait for all of them and aggregate failures. Synchronous work still runs on the calling thread. |

```csharp
await mediator.PublishAsync(new Events(new Placed(42)), token);
await mediator.PublishAsync(new Shipped(42), token, PublishStrategy.ParallelWhenAll);
```

Parallel subscribers share the current scope. Choose a sequential strategy if subscribers share a dependency that cannot process overlapping calls. [The notification tests](../tests/Zendiator.V2.Tests/NotificationTests.cs) exercise order, failures, strategy selection and overlapping work.

## Test a handler

Add `Zendiator.Testing` to the test project. Use a direct call to `ZendiatorTest.Create<THandler>` with a collection expression for the middleware. Pass constructor dependencies as additional services. The test mediator uses the generated route without building a DI container.

```csharp
var spy = new ZendiatorSpy();
spy.Replace<Nested, int>((query, token) => new(query.Value * 3));
var mediator = ZendiatorTest.Create<RootHandler>(middlewares: [new Scale(2)], spy: spy);
var result = await mediator.SendAsync(new Root(6));
```

In the [runnable test](../tests/Zendiator.V2.Tests/TestingTests.cs), the handler asks its injected `TestMediator` to send `Nested(7)`. The replacement supplies 21 and the middleware doubles it to 42. The spy records both calls in order. To verify DI lifetimes and disposal, use the real application registration in an integration test.

## Inspect and observe the result

Enable the [execution plan](diagnostics/configuration.md#execution-plan) to review registration order and inferred lifetimes in `obj/ZendiatorPlan.md`. The generator emits one `ZEN2100` diagnostic per route.

Call `c.UseOpenTelemetry()` and subscribe to the activity source and meter named `Zendiator`. The activity listener enables all instrumentation. A route named `CreateOrder` records `Zendiator.CreateOrder`, a duration in seconds in `zendiator.request.duration`, and a debug log when an `ILoggerFactory` is available. The [API sample](../samples/Zendiator.Sample.Api/Program.cs) attaches listeners and checks the counts.
