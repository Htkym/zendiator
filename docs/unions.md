# Generated unions and C# 15 unions in Zendiator 2.2

[日本語](unions.ja.md) · [Registration](dispatch.md) · [Runnable registration example](../samples/Zendiator.Sample.RequestUnions/README.md)

A request union lets one call accept several known messages. A response union lists the outcomes a handler or its middleware can return. A notification union selects a concrete event for publication.

## Generate a request union from registrations

Add `c.GenerateRequestUnion("OrderCommand")` to the configuration. Zendiator generates the request type and the dispatch overload together. A console application using .NET 10 or 11 needs `Zendiator` 2.2.0 and `Microsoft.Extensions.DependencyInjection` 10.0.0 or later.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.GenerateRequestUnion("OrderCommand"));
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

OrderCommand command = new Add(12);
Console.WriteLine(mediator.Send(in command));
command = new Remove(5);
Console.WriteLine(mediator.Send(in command));

public readonly record struct Add(int Quantity) : ISyncRequest<int>;
public readonly record struct Remove(int Quantity) : ISyncRequest<int>;

[Handler]
public sealed class Orders : ISyncRequestHandler<Add, int>, ISyncRequestHandler<Remove, int>
{
    public int Handle(Add request, CancellationToken token) => request.Quantity;
    public int Handle(Remove request, CancellationToken token) => -request.Quantity;
}
```

The program prints `12` and `-5`. The default composition creates `Zendiator.OrderCommand`. A named composition such as `Shop.Checkout` creates `Shop.Generated.Checkout.OrderCommand`. Pass the generated type to `Send` for synchronous handlers or `SendAsync` for asynchronous handlers.

The generator selects request routes after expanding modules and scanning handlers. If your application has unrelated routes, narrow the selection with the same predicates used for middleware. For example, when the order requests implement `IOrderCommand`, use `c.GenerateRequestUnion("OrderCommand", r => r.IsAssignableTo<IOrderCommand>())`. You can also use `r.HasAttribute<CommandAttribute>()`, `!`, `&&` and `||`.

Choose an unused type name known at compile time. At least two disjoint public cases must have the same dispatch method and result type. [ZEN2000](diagnostics/configuration.md) reports incompatible selections, duplicate names and collisions. Adding an incompatible route to the selection produces an error.

## Share an explicit union

For a contract defined separately from the mediator, reference `Zendiator` in the project that declares the type so its generator runs there. To use the two request types above, declare a public, top-level, non-generic type in the contracts project.

```csharp
[InlineUnion<Add, Remove>]
public readonly partial struct SharedCommand;
```

`[InlineUnion<…>]` accepts two to eight distinct, non-overlapping public case types. For example, add `Rename` as a third case with `[InlineUnion<Add, Remove, Rename>]`. Each case needs a compatible handler. To infer the cases from registrations, use `GenerateRequestUnion`.

Register `c.RequestUnion<SharedCommand>()` in the consuming project with handlers for both cases. The same declaration also works beside its registration in one compilation.

Both forms store a tag and a separate typed field for each case. `default` is empty, `HasValue` is false and dispatch rejects it. Constructors reject null reference cases. For reference cases, `TryGetValue` returns a non-null value on success and sets the output to `null` on failure. Implicit conversions and `TryGetValue(out T)` keep value cases unboxed. Reading the compatibility property `Value` as `object` can box a value. On frameworks without `UnionAttribute` and `IUnion`, the generator supplies internal declarations for the missing contracts. Existing C# 15 unions and hand-written inline types keep their current behavior.

In 2.1, constructing and dispatching a fresh two-case union allocated 0 B for both generated forms on [.NET 10](benchmarks/2.1.0/report-net10.md) and [.NET 11](benchmarks/2.1.0/report.md).

## Validate a request before dispatch

Create a console project targeting `net11.0` with C# 15. Add `Zendiator` 2.2.0 and `Microsoft.Extensions.DependencyInjection` 10.0.0. Use this `Program.cs` to process a credit and a debit.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(c => c.RequestUnion<Change>());
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

Change[] changes = [new Credit(10), new Debit(0)];
foreach (var change in changes)
{
    var outcome = await mediator.SendAsync(change);
    Console.WriteLine(outcome switch
    {
        Accepted ok => $"Accepted {ok.Amount}",
        InvalidAmount => "Invalid amount",
        _ => throw new InvalidOperationException()
    });
}

public union Change(Credit, Debit);
public union Outcome(Accepted, InvalidAmount);
public sealed record Accepted(int Amount);
public sealed record InvalidAmount;

public sealed record Credit(int Amount) : IRequest<Outcome>
{
    [Handler]
    public static ValueTask<Outcome> HandleAsync(Credit request, CancellationToken token)
        => new(new Outcome(new Accepted(request.Amount)));
}

[UseMiddleware<CheckDebit>]
public sealed record Debit(int Amount) : IRequest<Outcome>
{
    [Handler]
    public static ValueTask<Outcome> HandleAsync(Debit request, CancellationToken token)
        => new(new Outcome(new Accepted(-request.Amount)));
}

[Middleware]
public sealed class CheckDebit
{
    private static readonly InvalidAmount Invalid = new();
    public InvalidAmount? Before(Debit request) => request.Amount <= 0 ? Invalid : null;
}
```

The program prints `Accepted 10` and `Invalid amount`. `RequestUnion<Change>()` adds an overload for the input. `Outcome` needs no registration. `CheckDebit` returns an error for zero, so the debit handler never runs.

A nullable error from `Before` continues on `null`. The explicit alternative is `UnionOutcome<InvalidAmount>`. Return `default` to continue or a populated outcome to stop. The exact error type must appear in the response union. Otherwise the generator reports [ZEN2010](diagnostics/configuration.md#zen2010).

## Choose the input family

| Registration | Required routes | Generated operation |
| --- | --- | --- |
| `RequestUnion<T>()` for requests | Each case has the same dispatch family and a compatible result. | `Send` or `SendAsync` for single-handler requests |
| `RequestUnion<T>()` for streams | Each case produces compatible items. | `StreamAsync` returning `IAsyncEnumerable<TItem>` |
| `NotificationUnion<T>()` | The cases are events with matching publication routes. | `PublishAsync` and, for compatible synchronous routes, `Publish` |

Declare the input union and all its cases as `public`. Use at least two disjoint, non-nullable class or struct types. A `ref struct` cannot be a case. Keep the registered union separate from the concrete message types.

The mediator forwards the caller's token to the selected route and runs its normal pipeline. Empty input and unknown cases throw `ArgumentException` before dispatch.

The [stream union test](../tests/Zendiator.V2.Tests/StreamUnionTests.cs) exercises both cases. [Notification strategies](pipelines.md#publish-an-event) also apply when publishing through a union.

## Check allocation and representation

A reused reference case avoids constructing a new error on each rejection. Standard C# 15 unions can box value cases. For a frequently changing struct case, a custom `[Union]` type can store it inline and expose typed `TryGetValue` access. Reading `Value` as `object` can still box.

Keep custom constructors and `Value` consistent. The generator cannot prove arbitrary constructor behavior. See the [measured implementations](../benchmarks/Zendiator.V2Benchmarks/Scenarios.cs), [allocation results](benchmarks/2.0.0/report.md) and [runtime limits](release/known-limitations.md#dispatch-and-unions).

## Forward an inline request without boxing

Expose public `bool HasValue` and `bool TryGetValue(out TCase value)` for every case. The generated overload rejects empty input, then calls the matching typed route without reading `Value`. When typed accessors are incomplete, dispatch uses `Value`. Measure construction separately for ordinary language unions. See [both inline cases](../tests/Zendiator.V2.Tests/StreamUnionTests.cs).
