# Zendiator 2.2 for .NET 10 and .NET 11

Zendiator is a source-generated C# mediator for in-process CQRS. Use it to send commands and queries, publish notifications and consume asynchronous streams. The generator builds typed dispatch methods and middleware pipelines at compile time. It supports Native AOT.

## Send a request

The package contains separate `net10.0` and `net11.0` libraries. Use C# 14 or later. To run the example on .NET 11, change the framework to `-f net11.0`. In a console app, add the DI implementation alongside Zendiator. ASP.NET Core already includes it.

```sh
dotnet new console -n FirstRequest -f net10.0
cd FirstRequest
dotnet add package Zendiator --version 2.2.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

Replace `Program.cs` and run `dotnet run`. The program prints `42`.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator();
await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
Console.WriteLine(await mediator.SendAsync(new Add(20, 22)));

public readonly record struct Add(int Left, int Right) : IRequest<int>
{
    [Handler]
    public static ValueTask<int> HandleAsync(Add request, CancellationToken token)
        => new(request.Left + request.Right);
}
```

`AddZendiator()` scans the calling assembly for handlers. To discover handlers in another project, use `services.AddZendiator(c => c.ScanHandlers<MyHandler>())`. The generator includes only routes selected for that registration.

## Choose a guide

- [Register classes and middleware](https://github.com/Htkym/zendiator/blob/main/docs/getting-started.md) or [upgrade from earlier versions](https://github.com/Htkym/zendiator/blob/main/docs/upgrading.md).
- [Migrate from MediatR](https://github.com/Htkym/zendiator/blob/main/docs/migrating-from-mediatr.md) and [compare execution time and allocations](https://github.com/Htkym/zendiator/blob/main/benchmarks/README.md).
- [Generate request unions on .NET 10 and 11](https://github.com/Htkym/zendiator/blob/main/docs/unions.md) or [handle stream cancellation](https://github.com/Htkym/zendiator/blob/main/docs/streaming.md).

[日本語](https://github.com/Htkym/zendiator/blob/main/README.ja.md) · [Release notes](https://github.com/Htkym/zendiator/blob/main/docs/release/2.2.0-release-notes.md) · [Report an issue](https://github.com/Htkym/zendiator/issues)

## Inspect a route in 2.2

Hover over `SendAsync` in the example to find the link to `Add.HandleAsync`. The generated XML also lists middleware, [follow-up messages](https://github.com/Htkym/zendiator/blob/main/docs/pipelines.md#deliver-follow-up-messages) and optimizations. To write a Markdown table and diagram to `obj/ZendiatorPlan.md`, set [`ZendiatorEmitExecutionPlan`](https://github.com/Htkym/zendiator/blob/main/docs/diagnostics/configuration.md#execution-plan) to `true`.

Use [Zendiator.CodeFixes](https://www.nuget.org/packages/Zendiator.CodeFixes) for missing handler registrations, response union cases and subscription disposal. The [documentation index](https://github.com/Htkym/zendiator/blob/main/llms.txt) links to guides and examples.

## Publish progress updates

Add [Zendiator.PubSub](https://www.nuget.org/packages/Zendiator.PubSub) to subscribe by type or key. A new subscriber can receive the latest value immediately. Forward mediator notifications with `UsePubSub()` or use keyed topics independently. [Run the job progress example](https://github.com/Htkym/zendiator/blob/main/docs/pubsub.md#subscribe-to-one-job).
