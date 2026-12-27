# Zendiator 2.0 for .NET 10 and .NET 11

[日本語](README.ja.md) · [NuGet](https://www.nuget.org/packages/Zendiator) · [Upgrade from 1.x](docs/upgrading.md) · [Migrate from MediatR](docs/migrating-from-mediatr.md) · [Release notes](docs/release/2.0.0-release-notes.md)

Zendiator is a source-generated C# mediator for in-process CQRS commands, queries, notifications and asynchronous streams. It is an MIT-licensed MediatR alternative for applications that need typed dispatch and Native AOT support.

A Roslyn source generator reads `AddZendiator` at build time. It generates `IZendiator` overloads for the selected handlers and closes generic middleware for each route. You can inspect the [execution plan](docs/diagnostics/configuration.md#execution-plan) before running the application.

## Install

Use .NET 10 and C# 14 or later. C# 15 `union` declarations require the .NET 11 SDK. Add `Zendiator` to the project that registers the mediator. A console app also needs a DI container.

The commands assume a NuGet source with version 2.0.0. To try the checkout directly, [run the host or order API](samples/README.md#build-from-the-checkout).

```sh
dotnet new console -n FirstRequest -f net10.0
cd FirstRequest
dotnet add package Zendiator --version 2.0.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

## Send a CQRS request with SendAsync

Replace `Program.cs` with this code and run `dotnet run`. The program prints `42`.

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

`AddZendiator()` discovers handlers in the calling assembly. For a class handler, use `[Handler]` on an `IRequestHandler<TRequest, TResponse>` implementation. The [first application](docs/getting-started.md) adds a middleware stage that trims input before dispatch.

## Which API should I use?

| Goal | Zendiator 2.0 API |
| --- | --- |
| Send a query or command to one handler | [`SendAsync` or synchronous `Send`](docs/dispatch.md) |
| Collect results from several handlers in order | [`SendAllAsync` or `SendAll`](docs/dispatch.md#multiple-handlers) |
| Publish an in-process event to subscribers | [`PublishAsync` or synchronous `Publish`](docs/pipelines.md#publish-an-event) |
| Read or cancel an asynchronous stream | [`StreamAsync` with `await foreach`](docs/streaming.md) |
| Add validation, timing, retry or caching | [`[Middleware]` callbacks and `IMiddleware<TRequest, TResponse>`](docs/pipelines.md) |
| Return typed success or validation errors without exceptions | [C# 15 response unions and `UnionOutcome<T>`](docs/unions.md) |
| Dispatch a deserialized request from a known set | [`TrySendAsync` or `SendObjectAsync`](docs/aspnetcore.md#replay-an-outbox-message) |

For separate modules, use `AddZendiator<TModule>()`. Both registration forms support [assembly scans, explicit handlers and DI lifetimes](docs/dispatch.md). [Run the samples](samples/README.md) to try each API.

## NuGet packages

| Package | Where to install it |
| --- | --- |
| [Zendiator](src/Zendiator/README.md) | Application or module that calls `AddZendiator`. Includes the runtime, generator and diagnostics. |
| [Zendiator.Abstractions](src/Zendiator.Abstractions/README.md) | Shared libraries that define messages or implement handlers. |
| [Zendiator.AspNetCore](src/Zendiator.AspNetCore/README.md) | ASP.NET Core Minimal API that maps requests to POST endpoints. |
| [Zendiator.Testing](src/Zendiator.Testing/README.md) | Tests that run handlers with middleware and replace selected nested requests. |
| [Zendiator.CodeFixes](src/Zendiator.CodeFixes/README.md) | Projects that need Roslyn code actions for missing handlers or 1.x migration. |

## ASP.NET Core Minimal APIs and Native AOT

The [order API](samples/Zendiator.Sample.Api/Program.cs) maps `[MapPost("/api/orders")]` with `app.MapZendiatorEndpoints()`. A validation stage rejects a nonpositive quantity before the handler allocates an order number. The response union selects 201, 400 or 403. A missing validation case produces `ZEN2010` at build time.

The [integration guide](docs/aspnetcore.md) shows how to replay an outbox message with System.Text.Json and collect OpenTelemetry traces and metrics. Check [Native AOT requirements](docs/release/known-limitations.md#native-aot) before publishing.

## .NET mediator benchmarks

See the [benchmark guide](benchmarks/README.md) for paired 2.1.0 and 2.0.0 measurements, including new Pub/Sub workloads.

On this machine, Zendiator 2.1.0 had the lowest mean time and the smallest managed allocation in all 14 workloads on [.NET 10.0.16](benchmarks/README.md#net-10016) and .NET 11.0.1. It tied on allocation in 7 workloads on .NET 10 and 7 on .NET 11. The first two rows measure `SendAsync` with synchronous completion. See union construction and dispatch on [.NET 10](docs/benchmarks/2.1.0/report-net10.md) and [.NET 11](docs/benchmarks/2.1.0/report.md).

Each cell shows mean time and allocated bytes per operation. BenchmarkDotNet 0.15.8, .NET 11.0.1, Release, Windows 11 x64, Intel Core Ultra 7 258V, four performance cores. Six fresh processes per case alternated library order. A dash marks an unavailable workload. A dagger (†) marks each library tied for the smallest allocation before rounding.

| Workload | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.93 ns / 0 B† | 13.63 ns / 0 B† | 60.85 ns / 192 B | 60.62 ns / 56 B | 48.78 ns / 0 B† | 49.51 ns / 0 B† |
| SendAsync, 5 stages | 4.64 ns / 0 B† | 26.51 ns / 0 B† | 214.77 ns / 968 B | 128.49 ns / 496 B | 67.29 ns / 0 B† | 244.53 ns / 0 B† |
| Resolve again and send, 0 stages | 41.77 ns / 0 B† | 61.41 ns / 0 B† | 93.11 ns / 192 B | 112.56 ns / 56 B | 91.92 ns / 0 B† | 91.89 ns / 0 B† |
| Resolve again and send, 5 stages | 48.07 ns / 0 B† | 70.26 ns / 0 B† | 263.32 ns / 968 B | 171.05 ns / 496 B | 99.87 ns / 0 B† | 312.26 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 111.97 ns / 344 B | 181.20 ns / 568 B | 366.10 ns / 1,352 B | 274.89 ns / 872 B | 869.36 ns / 1,712 B | 600.41 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 231.81 ns / 0 B† | — | 1,315.27 ns / 4,392 B | 354.02 ns / <0.01 B | 300.03 ns / 0 B† | 1,003.17 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 36,675.96 ns / 0 B | 136,983.60 ns / 1,104 B | 265,611.37 ns / 3,496 B | 129,930.09 ns / 1,640 B | 136,294.90 ns / 1,104 B | 149,375.86 ns / 1,777.33 B |
| Stream 1,024 items, async, 5 stages | 208,244.58 ns / 0.02 B | 631,870.41 ns / 1,584 B | 1,020,288.95 ns / 4,456 B | 592,047.73 ns / 2,120 B | 706,405.41 ns / 1,584 B | 790,063.22 ns / 2,356 B |
| Stop at 1 of 16 items, sync, 5 stages | 137.89 ns / 0 B | 410.96 ns / 1,104 B | 1,003.14 ns / 3,496 B | 480.50 ns / 1,640 B | 426.94 ns / 1,104 B | 798.77 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 8,464.61 ns / <0.01 B | 28,959.63 ns / 1,583.33 B | 49,486.77 ns / 4,453.13 B | 37,571.51 ns / 2,119.38 B | 20,342.73 ns / 1,583.46 B | 48,978.72 ns / 2,327.04 B |
| Short-circuit at stage 1 of 3, warm | 3.06 ns / 0 B† | 7.58 ns / 0 B† | 145.05 ns / 552 B | 129.29 ns / 320 B | 53.56 ns / 0 B† | 156.31 ns / 288 B |
| Async hooks, first success in scope | 1,015.59 ns / 792 B | 1,050.29 ns / 864.00 B | 3,579.97 ns / 1,616 B | 1,561.24 ns / 1,136 B | 1,294.58 ns / 920 B | 1,094.23 ns / 1,128 B |
| Async hooks, warm success | 35.40 ns / 0 B† | 67.92 ns / 0 B† | 275.93 ns / 768 B | 170.07 ns / 320 B | 101.87 ns / 0 B† | 282.85 ns / 360 B |
| Async hooks, outer failure on first call | 6,410.83 ns / 1,656 B | 12,983.91 ns / 4,168.29 B | 10,251.57 ns / 3,712.10 B | 9,231.90 ns / 3,544.12 B | 9,092.22 ns / 3,328 B | 14,415.93 ns / 5,208.18 B |

[.NET 10 and .NET 11 results and methodology](benchmarks/README.md) · [Unrounded measurements](docs/benchmarks/2.1.0/comparison.json) · [Changelog](CHANGELOG.md) · [Report an issue](https://github.com/Htkym/zendiator/issues) · [MIT license](LICENSE)
