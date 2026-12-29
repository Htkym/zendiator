# Zendiator 2.2 registration, dispatch and DI lifetimes

[日本語](dispatch.ja.md) · [First request](getting-started.md) · [Middleware](pipelines.md) · [Build diagnostics](diagnostics/configuration.md)

## Register a composition

A composition is the set of routes and middleware behind one generated `IZendiator` interface. Add `using Zendiator;` to the registration project. The generator reads a direct call on `IServiceCollection`.

| Registration | Generated interface |
| --- | --- |
| `services.AddZendiator()` | `Zendiator.IZendiator` |
| `services.AddZendiator<Orders.Billing>()` | `Orders.Generated.Billing.IZendiator` |
| `services.AddZendiator<App>()` with a global marker | `Generated.App.IZendiator` |

A marker identifies the composition. The calling assembly supplies the default handler scan, even when the marker lives elsewhere. A configuration lambda can override that selection.

```csharp
services.AddZendiator<Orders.Billing>(c =>
{
    c.ScanHandlers<InvoiceHandler>();
    c.AddHandler<LookupHandler<Customer>>();
    c.AddNotification<InvoicePaid>();
    c.AddOpenMiddleware(typeof(Timing<,>));
});
```

- `ScanHandlers<T>()` selects accessible `[Handler]` classes and static methods in the assembly containing `T`.
- `AddHandler<T>()` selects one attributed type. Supply all type arguments for a generic handler.
- Explicit scans and handler selections combine. Include the calling assembly explicitly if you also need its handlers.
- `AddNotification<T>()` declares an event route, including events that have only base or interface subscribers.

Use one unconditional registration or assignment per statement. Repeated calls for the same composition must describe the same routes and middleware. Use separate marker types for different sets. The [multi-project host](../samples/Zendiator.Sample.Host/DependencyInjection.cs) combines a scan with an explicit closed generic handler.

## Match a request to a generated method

| Message | Handler | Call and return value |
| --- | --- | --- |
| `IRequest<T>` | `IRequestHandler<TRequest, T>` | `SendAsync` → `ValueTask<T>` |
| `IRequest` | `IRequestHandler<TRequest>` | `SendAsync` → `ValueTask` |
| `ISyncRequest<T>` | `ISyncRequestHandler<TRequest, T>` | `Send` → `T` |
| `ISyncRequest` | `ISyncRequestHandler<TRequest>` | `Send` → `void` |
| `IMultiRequest<T>` | Several `IRequestHandler<TRequest, T>` | `SendAllAsync` → `ValueTask<T[]>` |
| `ISyncMultiRequest<T>` | Several `ISyncRequestHandler<TRequest, T>` | `SendAll` → `T[]` or a count written to a span |
| `INotification` | `INotificationHandler<T>` or `ISyncNotificationHandler<T>` | [`PublishAsync` or `Publish`](pipelines.md#publish-an-event) |
| `IStreamRequest<T>` | `IStreamHandler<TRequest, T>` or `IStreamSourceHandler<TRequest, T, TCursor>` | [`StreamAsync` or `StreamSource`](streaming.md) |

`IQuery<T>` and `ICommand<T>` specialize `IRequest<T>`. Their matching query and command handlers use `SendAsync`. `ICommandHandler<TCommand>` returns `ValueTask<Unit>`. For a result-free `ValueTask` use `IRequestHandler<TRequest>`. The non-generic `IMultiRequest` and `ISyncMultiRequest` variants return no results.

A static `[Handler]` takes the message first. The generated code supplies the cancellation token and resolves other parameters from the active provider. The [order API](../samples/Zendiator.Sample.Api/Program.cs) injects `OrderIds` this way.

Use the concrete message type at the call site. For compatible registered requests, [generate a union](unions.md) with `c.GenerateRequestUnion("OrderCommand")` on .NET 10 or 11. You can also register a C# 15 union on .NET 11. For deserialized objects use [bounded object dispatch](aspnetcore.md#replay-an-outbox-message).

## Multiple handlers

A single-result request permits one handler per dispatch family. A multi-request runs handlers sequentially. Lower `[HandlerOrder]` values run first, with zero as the default. Ties use the fully qualified handler type name in ordinal order.

This console example prints `2 quotes: 40, 60`. The synchronous span overload writes the results into caller-owned storage. Pass the token explicitly. A short destination throws `ArgumentException` before any handler runs.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

Span<int> prices = stackalloc int[2];
var count = mediator.SendAll(new Quote(10), prices, CancellationToken.None);
Console.WriteLine($"{count} quotes: {prices[0]}, {prices[1]}");

public readonly record struct Quote(int Quantity) : ISyncMultiRequest<int>;

[Handler, HandlerOrder(-1)]
public sealed class Wholesale : ISyncRequestHandler<Quote, int>
{
    public int Handle(Quote request, CancellationToken token) => request.Quantity * 4;
}

[Handler]
public sealed class Retail : ISyncRequestHandler<Quote, int>
{
    public int Handle(Quote request, CancellationToken token) => request.Quantity * 6;
}
```

The array overloads allocate the result array. Each branch runs the middleware selected for that handler. A failure stops the sequence. Use [notifications](pipelines.md#publish-an-event) when you need a failure strategy and no results.

## Service lifetimes

Register instances, factories and lifetime overrides before `AddZendiator`. The generated registration preserves existing unkeyed descriptors. Check [lifetime diagnostics](diagnostics/configuration.md#lifetime-checks) if your registrations combine `TryAdd` and `Add` methods. Resolve a scoped mediator from an active scope and wait for all work, including stream disposal, before closing it.

| Receiver | Default behavior |
| --- | --- |
| Eligible stateless type in the compiling project | The generated calls and DI can share an instance. |
| Scoped service | Resolve on first use and reuse in that scope. |
| Transient service | Resolve for each invocation. DI tracks disposable instances it creates. |
| Static method | Resolve service parameters at the call site. |

The generator checks constructors, readonly fields, dependencies, disposal contracts and explicit lifetimes. It cannot infer the effect of static state or constructor side effects. Use `[Handler(Lifetime = ServiceLifetime.Transient)]` or `[Middleware(Lifetime = ServiceLifetime.Scoped)]` to set the lifetime explicitly.

The default mediator is a singleton if the entire composition can share its services. Otherwise the default is scoped. Forcing a singleton on a composition that requires a scope fails during registration.

`[ZendiatorComposition(ClosedServiceCache = ClosedServiceCacheMode.Auto)]` uses inline slots for up to eight cacheable services. Above eight, the first resolved service stays inline. Further resolutions allocate four-slot blocks on demand. `Inline` and `LazyBlocks` force the respective layouts. [Measurements for 151 routes](benchmarks/2.0.0/report.md#scale-code-generation-and-compatibility)

## Reuse a registration module

Call `services.AddZendiator(c => c.AddModule<BillingRoutes>())` to import registrations at that point in the pipeline. Keep the class and its single public static `Configure` method in the registering project. A module may import another module. Conditional statements, cycles or an unsupported predicate produce ZEN2000. Use a named composition when you need a distinct generated interface.

```csharp
[ZendiatorModule]
public sealed class BillingRoutes
{
    public static void Configure(ZendiatorConfiguration c)
    {
        c.AddHandler<InvoiceHandler>();
        c.UseMiddleware<Audit>(when: static r =>
            (r.IsAssignableTo<IInvoice>() || r.HasAttribute<AuditedAttribute>())
            && !r.HasAttribute<SkipAuditAttribute>());
    }
}
```

With the default inline layout, eligible scoped classes use generated activation slots. A single public constructor and no disposal contract are required. Direct resolution shares the scoped instance. Custom factories, transient services and disposable receivers retain container-managed resolution. For graphs that enter the container, initial resolution starts in DI so concurrent direct access acquires locks in the same order.

The generator filters unrelated base lists before binding symbols. In the [execution plan](diagnostics/configuration.md#execution-plan), `fused-scoped` identifies generated slots. The first call to a pre-registered service still uses the configured DI factory.

## Dispatch by runtime type

`SendObjectAsync` and `TrySendAsync` require an exact runtime type match. The generator emits a switch for up to 16 types. With 17 or more, the first dynamic call builds a `FrozenDictionary` and a 256-slot index. If the type in the slot differs from the request type, dispatch checks the dictionary. Register derived requests separately.
