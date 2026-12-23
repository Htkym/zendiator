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

Zendiator 2.0.0 had the lowest mean time and the lowest or tied managed allocation in all 14 workloads on this machine. The first two rows measure `SendAsync` with synchronous completion. See [suspending handlers and allocation limits](docs/benchmarks/2.0.0/report.md) for workloads that yield.

Each cell shows mean time and allocated bytes per operation. BenchmarkDotNet 0.15.8, .NET 11.0.1, Release, Windows 11 x64, Intel Core Ultra 7 258V, four performance cores. Six fresh processes per case alternated library order. A dash marks an unavailable workload.

| Workload | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 0.88 ns / 0 B | 7.94 ns / 0 B | 37.01 ns / 192 B | 38.96 ns / 56 B | 30.12 ns / 0 B | 28.41 ns / 0 B |
| SendAsync, 5 stages | 3.30 ns / 0 B | 16.28 ns / 0 B | 132.83 ns / 968 B | 83.07 ns / 496 B | 35.69 ns / 0 B | 160.17 ns / 0 B |
| Resolve again and send, 0 stages | 26.17 ns / 0 B | 32.91 ns / 0 B | 57.72 ns / 192 B | 67.90 ns / 56 B | 52.09 ns / 0 B | 55.92 ns / 0 B |
| Resolve again and send, 5 stages | 27.20 ns / 0 B | 37.80 ns / 0 B | 162.10 ns / 968 B | 109.31 ns / 496 B | 62.06 ns / 0 B | 178.35 ns / 0 B |
| New scope, one send, dispose, 5 stages | 72.13 ns / 344 B | 122.77 ns / 568 B | 208.33 ns / 1,352 B | 182.54 ns / 872 B | 575.52 ns / 1,712 B | 418.51 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 137.92 ns / 0 B | — | 865.21 ns / 4,392 B | 194.85 ns / 0 B | 158.16 ns / 0 B | 676.41 ns / 0 B |
| Stream 1,024 items, sync, 5 stages | 11,159.61 ns / 0 B | 88,736.20 ns / 1,104 B | 182,763.90 ns / 3,496 B | 89,633.34 ns / 1,640 B | 89,389.39 ns / 1,104 B | 106,101.77 ns / 1,768 B |
| Stream 1,024 items, async, 5 stages | 325,638.50 ns / 0 B | 603,249.68 ns / 1,584 B | 1,003,522.19 ns / 4,456 B | 615,719.04 ns / 2,120 B | 622,308.34 ns / 1,584 B | 685,413.60 ns / 2,328 B |
| Stop at 1 of 16 items, sync, 5 stages | 86.19 ns / 0 B | 269.65 ns / 1,104 B | 733.42 ns / 3,496 B | 351.81 ns / 1,640 B | 288.06 ns / 1,104 B | 565.40 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 838.89 ns / <0.01 B | 1,651.38 ns / 1,582.49 B | 2,879.64 ns / 4,441.13 B | 1,845.67 ns / 2,117.69 B | 1,737.02 ns / 1,581.75 B | 2,413.07 ns / 2,323.31 B |
| Short-circuit at stage 1 of 3, warm | 1.55 ns / 0 B | 4.52 ns / 0 B | 88.04 ns / 552 B | 79.43 ns / 320 B | 28.74 ns / 0 B | 107.48 ns / 288 B |
| Async hooks, first success in scope | 666.34 ns / 792 B | 775.06 ns / 864 B | 1,425.54 ns / 1,616 B | 885.73 ns / 1,136 B | 871.09 ns / 920 B | 782.75 ns / 1,128 B |
| Async hooks, warm success | 21.94 ns / 0 B | 43.63 ns / 0 B | 166.40 ns / 768 B | 116.28 ns / 320 B | 59.85 ns / 0 B | 188.10 ns / 360 B |
| Async hooks, outer failure on first call | 5,831.22 ns / 2,032 B | 8,334.93 ns / 4,168.24 B | 7,221.68 ns / 3,712.19 B | 6,182.15 ns / 3,544.13 B | 6,253.78 ns / 3,328 B | 9,810.03 ns / 5,208.29 B |

[.NET 10 and .NET 11 results and methodology](benchmarks/README.md) · [Unrounded measurements](docs/benchmarks/2.0.0/comparison.json) · [Changelog](CHANGELOG.md) · [Report an issue](https://github.com/Htkym/zendiator/issues) · [MIT license](LICENSE)
