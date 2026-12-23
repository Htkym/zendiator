# C# 15 request, response and notification unions in Zendiator 2.0

[日本語](unions.ja.md) · [Registration](dispatch.md) · [Runnable registration example](../samples/Zendiator.Sample.RequestUnions/README.md)

A request union lets one call accept several known messages. A response union lists the outcomes a handler or its middleware can return. A notification union selects a concrete event for publication.

## Validate a request before dispatch

Create a console project targeting `net11.0` with C# 15. Add `Zendiator` 2.0.0 and `Microsoft.Extensions.DependencyInjection` 10.0.0. Use this `Program.cs` to process a credit and a debit.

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
