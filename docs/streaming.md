# Stream results with Zendiator 2.0

[日本語](streaming.ja.md) · [Setup](getting-started.md) · [Filter and map example](../samples/Zendiator.Sample.GettingStarted/Program.cs)

## Read the first four items

Use `IStreamRequest<TItem>` for the message and `IStreamHandler<TRequest, TItem>` for the producer. Use the packages from the [console tutorial](getting-started.md) and replace `Program.cs`. This example starts a 16-item stream, prints the numbers 0 through 3 and exits early.

```csharp
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
using var request = new CancellationTokenSource();
using var reader = new CancellationTokenSource();

await foreach (var item in mediator.StreamAsync(new ReadNumbers(16), request.Token)
    .WithCancellation(reader.Token).ConfigureAwait(false))
{
    Console.WriteLine(item);
    if (item == 3)
        break;
}

public readonly record struct ReadNumbers(int Count) : IStreamRequest<int>;

[Handler]
public sealed class ReadNumbersHandler : IStreamHandler<ReadNumbers, int>
{
    public async IAsyncEnumerable<int> Handle(ReadNumbers request,
        [EnumeratorCancellation] CancellationToken token)
    {
        for (int i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}
```

The concrete `StreamAsync` overload returns a `PooledStream<TRequest, TItem>` struct. Keep the concrete type to avoid boxing. It supports `await foreach`, `WithCancellation` and `ConfigureAwait`. The [stream union overload](unions.md#choose-the-input-family) exposes `IAsyncEnumerable<TItem>`.

## Cancellation and disposal

| Operation | Ownership and timing |
| --- | --- |
| `StreamAsync` | Captures the request and API token. A null reference request fails at this call. |
| `GetAsyncEnumerator` | Rents an independent cursor. Copies of that enumerator share the same cursor. |
| First `MoveNextAsync` | Combines the tokens, checks cancellation and opens the producer. |
| Next move | Await the preceding move once. Read `Current` only when `MoveNextAsync` returns `true`. Overlapping moves fail. |
| `DisposeAsync` | Closes the source and unwinds entered stages. Keep the DI scope alive until disposal completes. |

Either token can cancel the operation. With two distinct cancellable tokens the cursor registers both against a reusable source. Discard the effective token when enumeration ends.

`await foreach` disposes the enumerator on exhaustion, `break` and exceptions. For manual enumeration, await `DisposeAsync` in a `finally` block. Wait for an outstanding move before disposing.

## Filter, transform or consume items

Use `Accept(request, item)` to keep an item and `Map(request, item)` to transform it. `AcceptAsync` and `MapAsync` can return `ValueTask<T>`. Each item passes through the innermost stage first. In [GettingStarted](../samples/Zendiator.Sample.GettingStarted/Program.cs), the producer yields 1 through 6. The stages keep even numbers, multiply them by ten and keep values up to 40. The output is `20, 40`.

Exit callbacks run in reverse order after the source closes. Each callback sees the request its own stage forwarded. If `After` fails, the same stage still runs `OnError` and `Finally`. The pipeline disposes acquired state after `Finally`. A cleanup failure can replace an earlier exception.

For explicit source ownership, implement `IStreamSourceHandler<TRequest, TItem, TCursor>` and return an independent cursor from `OpenAsync`. To push items to a sink, call `await mediator.StreamSource(request, token).ConsumeAsync(sink)`. An `IStreamSink<TItem>` returns `false` to stop normally. The caller owns the sink.

## When streams allocate

The generator can move a supported iterator body into its reusable cursor, including simple yield points and a single final `for` loop. It uses the original enumerator for unsupported bodies or unavailable source, including handlers in referenced assemblies. No opt-in attribute is required for automatic conversion.

The pool keeps one idle cursor per generated cursor type. Cold starts, simultaneous enumeration, cancellation, interface conversions, fallback iterators and producer code can allocate. [Allocation measurements](benchmarks/2.0.0/report.md#how-to-interpret-zero-allocation) separate controlled runs from thread-pool measurements. For private asynchronous helpers on a custom cursor, see [pooled producers](pooled-producer.md).
