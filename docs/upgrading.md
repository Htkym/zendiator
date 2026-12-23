# Upgrade to Zendiator 2.0

[日本語](upgrading.ja.md) · [Start a new project](getting-started.md)

Version 2 changes the public API and the generated interface. Rebuild the contracts, handlers and consuming applications together. Packages from the same major and minor release can differ in patch version. Keep the source generator and runtime together by referencing `Zendiator` in the registration project.

## Replace registrations

| In 1.x | In 2.0 |
| --- | --- |
| `using Zendiator.DependencyInjection` | `using Zendiator` |
| Assembly configuration or `Handlers<T>(DispatchFamily..., typeof(...))` | `c.ScanHandlers<Marker>()` or `c.AddHandler<HandlerType>()` |
| `Pipeline<...>`, `Stage.Hook` and `Stage.Wrapper` | `c.UseMiddleware<T>()`, `[UseMiddleware<T>]` or `c.AddOpenMiddleware(typeof(Stage<,>))` |
| Empty stream pipeline declaration | Register the stream handler. |
| Separate hook contracts | Add `[Middleware]` and implement only the lifecycle methods you need. |
| Wrapper contracts | Use `IMiddleware<TRequest,TResponse>` or `ISyncMiddleware<TRequest,TResponse>`. Constrain the struct continuation to `IContinuation` or `ISyncContinuation` with the same arguments. |
| Separate session factories | Return state from Before. Accept that state in After or Finally. The pipeline releases disposable state. |

Use the same registration lambda for `AddZendiator` and `AddZendiator<TModule>`. For `Orders.Billing`, resolve `Orders.Generated.Billing.IZendiator`. The default type is `Zendiator.IZendiator`. A composition can expose Send, SendAsync, SendAll, SendAllAsync, StreamAsync, Publish and PublishAsync according to the registered contracts.

Install the optional `Zendiator.CodeFixes` package as a private development dependency. Review the ZEN2002 preview before applying Fix All to the solution. The transformation covers recognized hook and wrapper contracts, including supported forwarding stream wrappers. Port custom acquisition, ownership and control flow explicitly. ZEN0035 adds an attribute to an existing handler. ZEN2001 can create a missing handler skeleton. Supply the implementation and register the handler when using explicit selection.

## Check service lifetime

Stateless, non-disposable classes with safe constructors can share an instance. A fully shareable composition defaults to a singleton mediator. A scoped dependency or an explicitly transient service makes the default mediator scoped. Register custom instances and factories before calling AddZendiator. DI owns the lifetime and disposal of those instances under its normal rules. Explicitly set `[Handler(Lifetime = ServiceLifetime.Transient)]` or the corresponding Middleware attribute if each call needs a fresh object.

For each matching route the generator registers the closed middleware type once, preserving any existing registration. With default registration, resolving a stateless middleware from DI returns the same instance the generated pipeline uses.

A stateless promotion is a structural check. If constructor side effects or mutable static state require a particular lifetime, declare it. Auto uses inline slots for up to eight cacheable services. For larger compositions it keeps the first resolved service inline and allocates blocks only for additional services. Resolving a second service creates an index and the required four-slot block. Explicit Inline and LazyBlocks remain available on the marker attribute. Scoped routes must finish before the scope is disposed.

## Check observable behavior

- Subscriber order follows HandlerOrder and then the fully qualified handler type. Publish calls synchronous handlers. PublishAsync includes synchronous and asynchronous handlers and supports all three strategies. The call's `strategy:` argument overrides `[Notification(Strategy = ...)]`, which overrides the composition default. Stop on first error is the default. Continue-and-aggregate invokes the remaining handlers. ParallelWhenAll starts each asynchronous operation before joining them.
- Register a disjoint union of requests with `RequestUnion<T>()`, or notifications with `NotificationUnion<T>()`. Every case needs a route in the same family with a compatible return type. Empty request unions fail before callbacks run. A nullable error returned by Before must appear in the response union. Use `UnionOutcome<T>` to express this explicitly.
- Bounded object dispatch recognizes registered request types. `TrySendAsync(value, out var pending, token)` returns false for unknown types. `SendObjectAsync` throws an ArgumentException for them. Consume each successful operation once.
- Stream enumerators own a pooled cursor until disposal. Await every move and disposal. See [stream ownership](streaming.md) and [runtime limits](release/known-limitations.md).

Rebuild with compiler output enabled if you inspect generated C#. Enable `ZendiatorEmitExecutionPlan` to review actual route order and lifetime decisions. See [diagnostics](diagnostics/configuration.md).
