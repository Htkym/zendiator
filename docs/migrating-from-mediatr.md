# Move a feature from MediatR

[日本語](migrating-from-mediatr.ja.md) · [Installation and first request](getting-started.md)

Start with one request and its handler. A host can register both libraries during the migration. Use qualified contract names where the namespaces overlap. Keep each request on one dispatch path to avoid duplicate work.

| Existing use | Zendiator 2.0 |
| --- | --- |
| Request with a result | `IRequest<T>`, `IRequestHandler<TRequest,T>`, `SendAsync` |
| Command without a result | `IRequest`, `IRequestHandler<TRequest>`, `SendAsync` |
| Synchronous calculation | `ISyncRequest<T>`, `ISyncRequestHandler<TRequest,T>`, `Send` |
| Multiple results | `IMultiRequest<T>` and `SendAllAsync`, or the sync equivalents |
| Notification | `INotification` and `INotificationHandler<T>` or `ISyncNotificationHandler<T>` |
| Async stream | `IStreamRequest<T>`, `IStreamHandler<TRequest,T>`, `StreamAsync` |
| Validation, tracing or resource lifetime | `[Middleware]` callbacks |
| Retry, fallback or a cache hit | `IMiddleware<TRequest,TResponse>` with a struct continuation |
| Runtime request type | `SendObjectAsync` or `TrySendAsync` over registered concrete request types |

Mark the handler with `[Handler]`. Implement HandleAsync with a ValueTask return and pass the cancellation token to downstream calls. Register the assembly once and resolve the generated interface from the same scope as your other request services.

```csharp
services.AddZendiator<Orders>(c =>
{
    c.ScanHandlers<CreateOrderHandler>();
    c.AddOpenMiddleware(typeof(Validate<,>));
    c.PublishStrategy = PublishStrategy.SequentialContinueAndAggregate;
});
```

For retries, await each continuation once and start another invocation when retrying. Check whether the handler is idempotent before retrying a write. A callback's OnError observes the exception. Use an around middleware to return a fallback. The [composed sample](../samples/Zendiator.Sample.ComposedApp/) demonstrates both retry and caching.

For notifications, check the subscriber order and error handling before switching. The default stops at the first failure. Use ParallelWhenAll only if shared scoped dependencies tolerate concurrency. A base or interface subscription also runs for compatible concrete event routes. Add an event with `c.AddNotification<T>()` if it has no direct subscriber and is outside the scanned application.

At a queue boundary, use an explicit set of known request types. Deserializing an object is a separate operation from dispatch. [Sample.Api](../samples/Zendiator.Sample.Api/Program.cs) includes an outbox contract, a source-generated JSON context, registration of the generated type-info modifier and replay under Native AOT.
