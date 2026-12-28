# Zendiator.Testing 2.1

Unit test a Zendiator request handler and its middleware without starting a host. `ZendiatorSpy` records requests in order and replaces selected nested requests. Use .NET 10 or .NET 11 with C# 14 or later.

```sh
dotnet add package Zendiator.Testing --version 2.1.0
dotnet add package Zendiator --version 2.1.0
```

## Replace a nested query

Run this example in a console project or use the [xUnit test](https://github.com/Htkym/zendiator/blob/main/tests/Zendiator.V2.Tests/TestingTests.cs). The handler sends `Nested(7)`, the spy returns `21` and `Scale` doubles the result. The output is `42 (2 calls)`.

```csharp
using Zendiator;
using Zendiator.Testing;

var spy = new ZendiatorSpy();
spy.Replace<Nested, int>((query, token) => new(query.Value * 3));
var mediator = ZendiatorTest.Create<RootHandler>(middlewares: [new Scale(2)], spy: spy);
var result = await mediator.SendAsync(new Root(6));
Console.WriteLine($"{result} ({spy.Calls.Count} calls)");

public sealed record Root(int Value) : IRequest<int>;
public sealed record Nested(int Value) : IRequest<int>;

[Handler]
public sealed class RootHandler(TestMediator sender) : IRequestHandler<Root, int>
{
    public ValueTask<int> HandleAsync(Root request, CancellationToken token)
        => sender.SendAsync(new Nested(request.Value + 1), token);
}

[Middleware]
public sealed class Scale(int factor)
{
    public int After(Root request, int result) => result * factor;
}
```

Call `ZendiatorTest.Create<THandler>` directly. Use a collection expression for middleware and pass constructor dependencies through `services`. Give each test its own spy. Use the [application registration](https://github.com/Htkym/zendiator/blob/main/docs/dispatch.md) to test scope boundaries, disposal or service resolution.

## Exercise other dispatch families

Use `Send`, `Publish`, `PublishAsync` or `StreamAsync` on the test mediator. Register replacements with `ReplaceSync`, `ReplacePublish`, `ReplacePublishAsync` or `ReplaceStream` on the spy. The spy records calls before applying replacements. A handler can request the production `IZendiator` directly. The generated proxy forwards calls without a replacement to the generated routes.

With `Zendiator.PubSub` referenced, `spy.Publisher<T>()` records published messages. Pass a real publisher to forward them. Keep and dispose the handle from `spy.Observe(subscriber)` to record deliveries. [Test examples](https://github.com/Htkym/zendiator/blob/main/tests/Zendiator.V2.Tests/TestingTests.cs)
