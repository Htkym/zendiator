# Migrate a MediatR request to Zendiator 2.1

[日本語](migrating-from-mediatr.ja.md) · [Install Zendiator](getting-started.md) · [Upgrade an existing Zendiator application](upgrading.md)

Migrate one request and its handler together. A host can register both mediators while you move features. Qualify overlapping names such as `MediatR.IRequest<T>` and `Zendiator.IRequest<T>`. Keep one active dispatch path per operation to avoid duplicate writes and events.

## Apply the Roslyn action

Install `Zendiator` and `Zendiator.CodeFixes` 2.1.0. Mark the latter `PrivateAssets="all"`. In a project referencing MediatR, select **Migrate MediatR to Zendiator** on ZEN2003. Use **Fix All** for related files in a project or solution. ZEN2003 has Info severity.

Review the changed requests, notifications, streams, handlers, pipeline behaviors and callers. Check `HandleAsync` return types, `next.InvokeAsync` arguments and registration order. Review custom DI setup, notifications or streams that lost their concrete type and continuations stored in variables manually. Build and exercise the new routes before removing unused MediatR references.

## Move a query

Replace `ISender.Send(query, token)` with `IZendiator.SendAsync(query, token)` on the generated interface. Use the concrete request type at the call site. Replace the handler's `Task<T> Handle` method with `ValueTask<T> HandleAsync`. Forward the cancellation token to downstream calls.

This [console project](getting-started.md#create-the-application) prints `42`. The explicit handler selection lets you migrate one feature without scanning every handler in the host.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.AddHandler<CalculateTotal>());
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new LineTotal(6, 7)));

public sealed record LineTotal(int Count, int Price) : IQuery<int>;

[Handler]
public sealed class CalculateTotal : IQueryHandler<LineTotal, int>
{
    public ValueTask<int> HandleAsync(LineTotal query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new(query.Count * query.Price);
    }
}
```

For a group of features, replace `c.AddHandler<CalculateTotal>()` with `c.ScanHandlers<CalculateTotal>()`. Resolve the mediator from the same scope as the request services.

## Translate the remaining contracts

| MediatR use | Zendiator 2.1 equivalent |
| --- | --- |
| `IRequest<T>` and `IRequestHandler<TRequest, T>` | `[Handler]` with the matching Zendiator interfaces, or `IQuery<T>` and `IQueryHandler<TQuery, T>` |
| `IRequest` and `IRequestHandler<TRequest>` | `IRequest` and `IRequestHandler<TRequest>` with a result-free `ValueTask` |
| `IPublisher.Publish` | `PublishAsync` with `INotificationHandler<T>` or `ISyncNotificationHandler<T>` |
| `ISender.CreateStream` | `StreamAsync` with `IStreamRequest<T>` and `IStreamHandler<TRequest, T>` |
| `IPipelineBehavior<TRequest, TResponse>` | [Lifecycle callbacks or a typed continuation](pipelines.md) |
| `ISender.Send(object, token)` | [`SendObjectAsync` or `TrySendAsync`](aspnetcore.md#replay-an-outbox-message) for known request types |

For synchronous calculations, use `ISyncRequest<T>` and `Send`. For several ordered responses, use `IMultiRequest<T>` and `SendAllAsync`. See the [dispatch reference](dispatch.md) for return types.

## Check behavior before switching traffic

- Compare the original result, error and cancellation paths. Await each `ValueTask` once. Keep the call and the await inside the same `try` block.
- Put validation in `Before`, result changes in `After` and cleanup in `Finally`. `OnError` observes exceptions. Use a continuation to return a fallback or retry an idempotent operation.
- Review [subscriber order and failure handling](pipelines.md#publish-an-event). The default stops at the first failure. A concrete event can also reach base and interface subscribers. Parallel subscribers share the same scope.
- For [streams](streaming.md), test early exit and cancellation while the scope is still open. For [outbox messages](aspnetcore.md#replay-an-outbox-message), test previously stored payloads before changing the consumer.

The optional [code fixes](../src/Zendiator.CodeFixes/README.md) handle Zendiator diagnostics. Port MediatR registrations and behaviors explicitly.
