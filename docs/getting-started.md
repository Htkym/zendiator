# Send a request

[日本語](getting-started.ja.md) · [Runnable project](../samples/Zendiator.Sample.GettingStarted/)

Use .NET 10 and C# 14 or newer. Add `Zendiator` 2.0.0 and the DI implementation to a console application. Use .NET 11 and C# 15 for the union examples.

```sh
dotnet new console -n Orders -f net10.0
cd Orders
dotnet add package Zendiator --version 2.0.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

Replace Program.cs with the following program.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new Greet(" Ada ")));

[UseMiddleware<TrimName>]
public sealed record Greet(string Name) : IRequest<string>;

[Handler]
public sealed class Greeting : IRequestHandler<Greet, string>
{
    public ValueTask<string> HandleAsync(Greet request, CancellationToken token)
        => new($"Hello, {request.Name}!");
}

[Middleware]
public sealed class TrimName
{
    public Greet Before(Greet request) => request with { Name = request.Name.Trim() };
}
```

Run `dotnet run`. The output is `Hello, Ada!`. The generator discovers Greeting in this assembly, attaches TrimName to Greet and creates the typed overload.

## Choose a composition

The default interface is `Zendiator.IZendiator`. A marker type selects a separate interface. A marker named Billing in the Orders namespace produces `Orders.Generated.Billing.IZendiator`. Alias the interface if you resolve more than one composition.

```csharp
services.AddZendiator<Billing>(c =>
{
    c.ScanHandlers<Billing>();
    c.UseMiddleware<Audit>(when: static r => r.IsAssignableTo<IAudited>());
    c.AddOpenMiddleware(typeof(Timing<,>));
});
```

An empty registration scans the calling assembly. Use `ScanHandlers<T>()` for the assembly containing T or `AddHandler<T>()` for a particular attributed class. Multiple calls combine their selections. Register each composition with a consistent set of routes. Use direct calls and a simple lambda so the generator can read them.

Use `ISyncRequest<T>` and `ISyncRequestHandler<TRequest,T>` for synchronous work. For a colocated handler, put `[Handler]` on a static method with the request as its first parameter. The generator resolves other services from the active provider and forwards the cancellation token. See [Sample.Api](../samples/Zendiator.Sample.Api/Program.cs).

## Compose middleware

A `Before` method may return a replacement request. A matching `After` can replace the response. For a timer or resource, return a distinct state type and accept it in `After` or `Finally`. Each stage that acquires a disposable state releases it after its exit callback. Use `BeforeAsync`, `AfterAsync`, `OnErrorAsync` and `FinallyAsync` for asynchronous work. Synchronous callbacks also work on asynchronous routes.

```csharp
[Middleware]
public sealed class Timing<TRequest, TResponse>
{
    public long Before(in TRequest request) => System.Diagnostics.Stopwatch.GetTimestamp();

    public void Finally(in TRequest request, long started, Exception? error)
        => Console.WriteLine(System.Diagnostics.Stopwatch.GetElapsedTime(started));
}
```

Use `IMiddleware<TRequest,TResponse>` with a struct continuation when you need to skip or repeat the next operation. [ComposedApp](../samples/Zendiator.Sample.ComposedApp/) demonstrates retry, cache hits, ordered multi-dispatch and a transformed stream. See [upgrading](upgrading.md) for service lifetimes and [diagnostics](diagnostics/configuration.md) for the generated execution plan.
