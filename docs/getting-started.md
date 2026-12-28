# Build a request pipeline with Zendiator 2.1

[日本語](getting-started.ja.md) · [Run a larger example](../samples/README.md) · [Upgrade from 1.x](upgrading.md)

Build a console app that greets a user. A middleware stage removes spaces from the input before the handler sees it. Use .NET 10 or .NET 11 with C# 14 or later. To target .NET 11, replace `-f net10.0` with `-f net11.0`. NuGet selects the library for that framework.

## Create the application

```sh
dotnet new console -n Greetings -f net10.0
cd Greetings
dotnet add package Zendiator --version 2.1.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

`Zendiator` supplies the source generator, runtime and contracts. The second package implements the DI container. ASP.NET Core provides a container already.

## Write the handler and middleware

Replace `Program.cs` with the following code.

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

Run `dotnet run` from the `Greetings` directory. Expect `Hello, Ada!`. The input contains two spaces around the name. `TrimName.Before` creates a copy without those spaces. The generator passes the copy to `Greeting.HandleAsync`.

`AddZendiator()` scans the calling assembly for `[Handler]` and generates the `SendAsync(Greet)` overload on `Zendiator.IZendiator`. The middleware applies only to `Greet` because the message carries `[UseMiddleware<TrimName>]`.

## Restrict the module to one handler

To give the billing module its own interface, replace `services.AddZendiator();` with this registration.

```csharp
services.AddZendiator<Orders.Billing>(c => c.AddHandler<Greeting>());
```

Resolve the generated billing interface in place of the original `var mediator` line.

```csharp
var mediator = scope.ServiceProvider.GetRequiredService<Orders.Generated.Billing.IZendiator>();
```

Add the marker at the end of `Program.cs`.

```csharp
namespace Orders
{
    public sealed class Billing;
}
```

Run `dotnet run` again. The output stays `Hello, Ada!`. Only the selected handler contributes routes to the billing interface. The request still selects `TrimName`.

A missing handler attribute produces [ZEN0035](diagnostics/ZEN0035.md) on an explicit registration. For a missing typed overload, check the [selected routes and execution plan](diagnostics/configuration.md).

[Select handlers in other assemblies](dispatch.md) · [Add callbacks or a retry policy](pipelines.md) · [Stream results](streaming.md)
