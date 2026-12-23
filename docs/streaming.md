# Streaming

[日本語](streaming.ja.md) · [Runnable example](../samples/Zendiator.Sample.GettingStarted/Program.cs)

Use an `IStreamRequest<TItem>` and an attributed `IStreamHandler<TRequest,TItem>`. Register the handler as usual. A named composition also works without middleware.

```csharp
[Handler]
public sealed class ReadNumbersHandler : IStreamHandler<ReadNumbers, int>
{
    public async IAsyncEnumerable<int> Handle(ReadNumbers request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        for (int i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}

public readonly record struct ReadNumbers(int Count) : IStreamRequest<int>;
```

Keep the typed return value to avoid boxing. The struct supports `await foreach`, `WithCancellation` and `ConfigureAwait`.

```csharp
await foreach (var item in mediator.StreamAsync(new ReadNumbers(16), requestToken)
    .WithCancellation(readerToken).ConfigureAwait(false))
{
    if (item == 3)
        break;
}
```

The call creates a description of the stream. Each enumeration rents its own cursor and acquires the upstream resource on first movement. The generated cursor can resume a suspended move and asynchronously close the source. The pool retains one idle cursor for each generated cursor type.

## Ownership and cancellation

- Keep the DI scope open until enumeration and disposal finish. `await foreach` also disposes on break or failure.
- Await a move once before reading Current, moving again or disposing. Overlapping moves fail. If you call GetAsyncEnumerator yourself, await DisposeAsync in a finally block. A copied enumerator refers to the same lease.
- The API and enumerator tokens both cancel the enumeration. When both are cancellable and distinct, two registrations feed a reusable source. Do not retain the effective token or cursor beyond the enumeration.
- Normal exhaustion and early exit release the source, then unwind the middleware in reverse order. Mapping and exit callbacks receive the request passed on by their own stage. If After fails, that stage's OnError and Finally callbacks still run. A disposable state acquired by Before is released after Finally. A cleanup exception can replace an earlier exception.

## Transform items or use a custom source

Use `Accept(request, item)` for a filter and `Map(request, item)` to transform a value. Their async counterparts may return ValueTask. The innermost stage processes each item first. The [composed sample](../samples/Zendiator.Sample.ComposedApp/) shows filtering and mapping.

The generator recognizes supported source iterators, including a single final for loop and simple yield points. It falls back to the original enumerator when it cannot safely lower the body, including opaque implementations in referenced assemblies. A fallback may allocate. Use `IStreamSourceHandler<TRequest,TItem,TCursor>` for explicit control of the upstream cursor. For a push-style consumer call `mediator.StreamSource(request, token).ConsumeAsync(sink)` with an `IStreamSink<TItem>`. Returning false stops consumption.

[GeneratePooledProducer](pooled-producer.md) remains an optional optimization for eligible producer helpers. The typed path can reuse its cursor without this attribute. Cold starts, simultaneous enumerations, cancellation, user code, conversion to IAsyncEnumerable and non-pooled upstream operations can all allocate.
