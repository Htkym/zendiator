# Upgrade to Zendiator 2.2

[日本語](upgrading.ja.md) · [2.2.0 release notes](release/2.2.0-release-notes.md) · [New project](getting-started.md)

## Update an application from 2.0 or 2.1

Update each Zendiator package you use to 2.2.0 and rebuild the projects that generate code. NuGet selects `net10.0` or `net11.0` for each runtime package.

- To keep writing `obj/ZendiatorPlan.md`, set [`ZendiatorEmitExecutionPlan`](diagnostics/configuration.md#execution-plan) to `true` in your project. The marker attribute alone enables route diagnostics.
- Review [HTTP routes and authorization](aspnetcore.md#group-endpoints-and-apply-authorization). The generator now maps MVC verb attributes with explicit templates on handler methods. Remove duplicate method and path pairs. Check request and handler metadata, especially `[AllowAnonymous]`.
- Check the effective DI registrations if new [lifetime diagnostics](diagnostics/configuration.md#lifetime-checks) appear. The audit now recognizes `TryAddScoped`, `TryAddSingleton` and `TryAddTransient`.

If you are upgrading from 2.0, these features are also available.

- For dynamic subscriptions, add [Zendiator.PubSub](pubsub.md). Call `UsePubSub()` only when you want the mediator to forward notifications.
- On either framework, use [`GenerateRequestUnion`](unions.md) to create a request type from registrations. The C# `union` keyword requires .NET 11 and C# 15.
- Check [diagnostics](diagnostics/configuration.md) for shared scoped dependencies in parallel handlers (`ZEN2015`), singletons capturing scoped services (`ZEN2016`) and discarded subscriptions (`ZEN2030`).

The remaining steps cover migration from 1.x.

## Migrate 1.x contracts

Zendiator 2.0 changes the public contracts and generated interfaces. Rebuild the contracts, handlers and hosts together. Replacing a runtime DLL in an existing 1.x application is insufficient.

## Update package references

Set `Zendiator`, direct references to `Zendiator.Abstractions` and any optional Zendiator packages to 2.2.0. The runtime and contracts must match in major and minor version. Patches can differ. Use .NET 10 and C# 14 or later, or .NET 11 and C# 15 for `union` declarations.

Keep `Zendiator` in the project containing `AddZendiator`. The package includes the generator and its interceptor configuration. Libraries that only define contracts or handlers can reference `Zendiator.Abstractions`. See [package selection](../README.md#nuget-packages).

## Replace registration and middleware

| Zendiator 1.x | Zendiator 2.2 |
| --- | --- |
| `using Zendiator.DependencyInjection;` | `using Zendiator;` |
| `Handlers<TRequest>(DispatchFamily.SendAsync, typeof(THandler))` | `c.AddHandler<THandler>()`. The handler contract determines the method. |
| Assembly selection | `c.ScanHandlers<TMarker>()` or omit selections to scan the calling assembly. |
| Open handler registration | Select each required constructed handler with `c.AddHandler<LookupHandler<Product>>()`. |
| `Pipeline<T>` and `Stage.Hook<TStage>()` | `c.UseMiddleware<TStage>()`, `[UseMiddleware<TStage>]` or `c.AddOpenMiddleware(typeof(Stage<,>))` |
| Empty stream pipeline | Register the stream handler alone. |
| Request and response transforms, observers | `[Middleware]` with `Before`, `After`, `OnError` or `Finally` and their asynchronous variants |
| `Stage.Wrapper` or a pipeline behavior | `IMiddleware<TRequest, TResponse>` and `IContinuation<TRequest, TResponse>`, or their synchronous equivalents |
| Session factory | Return state from `Before`. The pipeline disposes acquired state after the exit callbacks. |

The following .NET 10 console example replaces a named asynchronous route with one input transform. The handler receives 21 and the program prints `42`.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Generated.Billing;

var services = new ServiceCollection();
services.AddZendiator<Billing>(c =>
{
    c.AddHandler<DoubleHandler>();
    c.UseMiddleware<Increment>();
});
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new DoubleInput(20)));

public sealed class Billing;
public sealed record DoubleInput(int Value) : IRequest<int>;

[Handler]
public sealed class DoubleHandler : IRequestHandler<DoubleInput, int>
{
    public ValueTask<int> HandleAsync(DoubleInput request, CancellationToken token)
        => new(request.Value * 2);
}

[Middleware]
public sealed class Increment
{
    public DoubleInput Before(DoubleInput request) => request with { Value = request.Value + 1 };
}
```

`Billing` is in the global namespace. A marker named `Orders.Billing` instead generates `Orders.Generated.Billing.IZendiator`. The default registration generates `Zendiator.IZendiator`. Both accept the same lambda.

## Apply Roslyn code fixes

Install [Zendiator.CodeFixes](../src/Zendiator.CodeFixes/README.md) with `PrivateAssets="all"`. Preview **Migrate to Zendiator v2** on `ZEN2002` before applying **Fix All** to the solution. Review the resulting registrations.

The action recognizes supported 1.x contracts and simple stream wrappers that forward the same request and token. Migrate session factories, custom cursor ownership and changes to stream input manually. Use `ZEN0035` to add a missing attribute and `ZEN2001` to generate or register a handler. Implement any generated skeleton.

## Verify the migration

| Check | What to verify |
| --- | --- |
| [Lifetimes](dispatch.md#service-lifetimes) | Stateless types can share instances. Transients resolve per invocation. Declare the lifetime when identity or constructor timing matters. Register custom services before `AddZendiator`. |
| [Middleware](pipelines.md#callback-order-and-state) | Confirm stage order, request replacements, exception handling and disposal on success, failure and cancellation. |
| [Notifications](pipelines.md#publish-an-event) | Check base and interface subscriptions, ordering, and the failure strategy. `PublishAsync` includes synchronous subscribers. |
| [Unions](unions.md) | Use disjoint input cases with compatible routes. Include every validation error in the response. An empty input still fails before dispatch. |
| [Streams](streaming.md) | Verify first movement, early exit and cancellation. Keep the scope open through disposal. |
| [Object dispatch](aspnetcore.md#replay-an-outbox-message) | Replay a known command. Check the unknown-type branch before accepting stored data. |

Run `dotnet restore` and `dotnet build`. Compare the [generated plan](diagnostics/configuration.md#execution-plan) with the intended registrations. Test both repeated calls in the same scope and the first call in a new scope.
