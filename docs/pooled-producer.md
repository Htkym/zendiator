# Pool a custom producer operation in Zendiator 2.0

[Stream ownership](streaming.md) · [Generator diagnostics](diagnostics/configuration.md#opt-in-pooled-producers)

`[GeneratePooledProducer]` lets explicit calls to a private `async ValueTask<bool>` helper reuse the operation's state machine. Use it when a custom cursor suspends inside `MoveNextAsync`. An ordinary `async IAsyncEnumerable<T>` handler already qualifies for [automatic conversion](streaming.md#when-streams-allocate) when its body is supported.

This feature is experimental. The accepted method bodies and diagnostics can change within 2.x.

## Try the helper

Add `Zendiator` 2.0.0 to a .NET 10 console project with C# 14 or later. This example prints `True` and then `False`. Each call suspends before it checks whether an item remains.

```csharp
var producer = new SingleItemProducer(CancellationToken.None);
Console.WriteLine(await producer.MoveNextAsync());
Console.WriteLine(await producer.MoveNextAsync());

public sealed partial class SingleItemProducer(CancellationToken token)
{
    private bool _available = true;

    public ValueTask<bool> MoveNextAsync() => MovePendingAsync();

    [Zendiator.GeneratePooledProducer]
    private async ValueTask<bool> MovePendingAsync()
    {
        token.ThrowIfCancellationRequested();
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        return TakeItem();
    }

    private bool TakeItem()
    {
        var available = _available;
        _available = false;
        return available;
    }
}
```

Await each operation exactly once. The attribute affects supported direct calls to the helper. Reflection still invokes the original method. The compiler's implicit `await foreach` calls keep their normal behavior. Each enumeration needs its own cursor.

## Resolve a rejected producer

- For `ZEN0040`, use a private, parameterless instance method in a top-level, non-generic partial class. Use supported token checks, await expressions, returns and cleanup blocks.
- For `ZEN0041`, inspect each call site. Avoid recursive calls and passing the method as a delegate.
- For `ZEN0042`, check generated helper names, framework support and binding. A primary-constructor parameter must bind to the same value in the generated code.

Local declarations, local functions, lambdas, dynamic operations and generic or virtual methods can prevent pooling. Keep `Zendiator.Generated.Interceptors` in `InterceptorsNamespaces` if your project overrides that setting. Remove the opt-in attribute to keep the original helper when the generator rejects it.
