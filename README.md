# Zendiator 2.1 for .NET 10 and .NET 11

[日本語](README.ja.md) · [NuGet](https://www.nuget.org/packages/Zendiator) · [Upgrade from 2.0 or 1.x](docs/upgrading.md) · [Migrate from MediatR](docs/migrating-from-mediatr.md) · [Release notes](docs/release/2.1.0-release-notes.md)

Zendiator is a source-generated C# mediator for in-process CQRS commands, queries, notifications and asynchronous streams. It is an MIT-licensed MediatR alternative for applications that need typed dispatch and Native AOT support.

A Roslyn source generator reads `AddZendiator` at build time. It generates `IZendiator` overloads for the selected handlers and closes generic middleware for each route. You can inspect the [execution plan](docs/diagnostics/configuration.md#execution-plan) before running the application.

With [**Zendiator.PubSub**](#track-job-progress-with-pubsub), subscribe to a job by key, replay its latest update and stream progress to the browser. In our [benchmarks](benchmarks/README.md), publishing to 16 subscribers that completed synchronously allocated **0 B** on both .NET 10 and .NET 11.

## Install

NuGet selects the matching `net10.0` or `net11.0` library. Use C# 14 or later. For .NET 11, use `-f net11.0` in the example below. The .NET 11 SDK also supports C# 15 `union` declarations. Add `Zendiator` to the project that registers the mediator. A console app also needs a DI container.

To try the checkout directly, [run the host or order API](samples/README.md#build-from-the-checkout).

```sh
dotnet new console -n FirstRequest -f net10.0
cd FirstRequest
dotnet add package Zendiator --version 2.1.0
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

## Track job progress with Pub/Sub

A dashboard opens after an export has started. Subscribe to the job key to get the current percentage immediately, then receive live updates.

In the console project above, add the optional package and replace `Program.cs`. Pub/Sub works independently of `AddZendiator`.

```sh
dotnet add package Zendiator.PubSub --version 2.1.0
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.PubSub;

var services = new ServiceCollection();
services.AddZendiatorPubSub(o => o.AddKeyedTopic<string, int>(replayLatest: true));
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var publisher = scope.ServiceProvider.GetRequiredService<IPublisher<string, int>>();
var subscriber = scope.ServiceProvider.GetRequiredService<ISubscriber<string, int>>();

await publisher.PublishAsync("export", 25);
using var subscription = subscriber.Subscribe(
    "export", percent => Console.WriteLine($"{percent}%"), replayLatest: true);
await publisher.PublishAsync("import", 50);
await publisher.PublishAsync("export", 75);
```

Run `dotnet run`. The subscriber receives `25%` on subscription and `75%` on the next export update. The `import` event goes to a different key. Disposing the subscription stops delivery.

Use [`StreamAsync` and SSE](docs/pubsub.md#connect-a-topic-to-sse) to send progress to a browser. Use [`UsePubSub()`](docs/pubsub.md#forward-static-notifications) to forward notifications from the mediator. Topics are scoped by default and live in the current process.

## Which API should I use?

| Goal | Zendiator 2.1 API |
| --- | --- |
| Send a query or command to one handler | [`SendAsync` or synchronous `Send`](docs/dispatch.md) |
| Collect results from several handlers in order | [`SendAllAsync` or `SendAll`](docs/dispatch.md#multiple-handlers) |
| Notify registered handlers | [`PublishAsync` or synchronous `Publish`](docs/pipelines.md#publish-an-event) |
| Subscribe at runtime by type or key | [`Zendiator.PubSub`](docs/pubsub.md) |
| Enqueue durable work and notify after commit | [`Cascaded` and `IOutboxSink`](docs/pipelines.md) |
| Read or cancel an asynchronous stream | [`StreamAsync` with `await foreach`](docs/streaming.md) |
| Add validation, timing, retry or caching | [`[Middleware]` callbacks and `IMiddleware<TRequest, TResponse>`](docs/pipelines.md) |
| Send several registered requests through one type | [`GenerateRequestUnion("OrderCommand")`](docs/unions.md) |
| Return typed success or validation errors without exceptions | [C# 15 response unions and `UnionOutcome<T>`](docs/unions.md) |
| Dispatch a deserialized request from a known set | [`TrySendAsync` or `SendObjectAsync`](docs/aspnetcore.md#replay-an-outbox-message) |

For separate modules, use `AddZendiator<TModule>()`. Both registration forms support [assembly scans, explicit handlers and DI lifetimes](docs/dispatch.md). [Run the samples](samples/README.md) to try each API.

## NuGet packages

| Package | Where to install it |
| --- | --- |
| [Zendiator](src/Zendiator/README.md) | Application or module that calls `AddZendiator`. Includes the runtime, generator and diagnostics. |
| [Zendiator.Abstractions](src/Zendiator.Abstractions/README.md) | Shared libraries that define messages or implement handlers. |
| [Zendiator.PubSub](src/Zendiator.PubSub/README.md) | Applications with typed or keyed subscriptions, latest-value replay or bounded streams. |
| [Zendiator.AspNetCore](src/Zendiator.AspNetCore/README.md) | Minimal APIs with HTTP routes, OpenAPI metadata and SSE. |
| [Zendiator.Testing](src/Zendiator.Testing/README.md) | Tests that run handlers with middleware and replace selected nested requests. |
| [Zendiator.CodeFixes](src/Zendiator.CodeFixes/README.md) | Projects that need Roslyn code actions for missing handlers or migration from MediatR or 1.x. |

## ASP.NET Core Minimal APIs and Native AOT

The [order API](samples/Zendiator.Sample.Api/Program.cs) maps `[MapPost("/api/orders")]` with `app.MapZendiatorEndpoints()`. A validation stage rejects a nonpositive quantity before the handler allocates an order number. The response union selects 201, 400 or 403. A missing validation case produces `ZEN2010` at build time.

The [integration guide](docs/aspnetcore.md) shows how to replay an outbox message with System.Text.Json and collect OpenTelemetry traces and metrics. Check [Native AOT requirements](docs/release/known-limitations.md#native-aot) before publishing.

## .NET mediator benchmarks

### Pub/Sub

| In-process Pub/Sub operation | .NET 10.0.16 | .NET 11.0.0 |
| --- | ---: | ---: |
| Publish to 16 async subscribers that complete synchronously | 23.53 ns / 0 B | 22.05 ns / 0 B |
| Publish to four subscribers by string key | 9.91 ns / 0 B | 9.58 ns / 0 B |
| Subscribe, publish and dispose one subscription | 38.47 ns / 0 B | 38.72 ns / 0 B |

The table shows the median time and managed allocation per operation after warmup. See the [.NET 10](docs/benchmarks/2.1.0/report-net10.md) and [.NET 11](docs/benchmarks/2.1.0/report.md) reports for the eight runs and conditions. These measurements exclude console output, HTTP and SSE.

### Mediator dispatch

[All workloads and reproduction steps](benchmarks/README.md)

On this machine, Zendiator 2.1.0 had the lowest mean time and the smallest managed allocation in all 14 workloads on [.NET 10.0.16](benchmarks/README.md#net-10016) and .NET 11.0.1. It tied on allocation in 7 workloads on .NET 10 and 7 on .NET 11. The first two rows measure `SendAsync` with synchronous completion. See union construction and dispatch on [.NET 10](docs/benchmarks/2.1.0/report-net10.md) and [.NET 11](docs/benchmarks/2.1.0/report.md).

Each cell shows mean time and allocated bytes per operation. BenchmarkDotNet 0.15.8, .NET 11.0.1, Release, Windows 11 x64, Intel Core Ultra 7 258V, four performance cores. Six fresh processes per case alternated library order. A dash marks an unavailable workload. A dagger (†) marks each library tied for the smallest allocation before rounding.

| Workload | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.36 ns / 0 B† | 10.36 ns / 0 B† | 44.99 ns / 192 B | 54.62 ns / 56 B | 37.97 ns / 0 B† | 35.62 ns / 0 B† |
| SendAsync, 5 stages | 5.69 ns / 0 B† | 19.63 ns / 0 B† | 172.44 ns / 968 B | 111.41 ns / 496 B | 43.21 ns / 0 B† | 180.18 ns / 0 B† |
| Resolve again and send, 0 stages | 31.33 ns / 0 B† | 42.81 ns / 0 B† | 72.58 ns / 192 B | 87.54 ns / 56 B | 64.77 ns / 0 B† | 68.26 ns / 0 B† |
| Resolve again and send, 5 stages | 33.83 ns / 0 B† | 49.79 ns / 0 B† | 200.79 ns / 968 B | 134.07 ns / 496 B | 72.68 ns / 0 B† | 214.25 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 89.59 ns / 344 B | 152.53 ns / 568 B | 283.86 ns / 1,352 B | 234.89 ns / 872 B | 594.29 ns / 1,712 B | 488.81 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 173.53 ns / 0 B† | — | 1,110.20 ns / 4,392 B | 248.59 ns / 0 B† | 223.77 ns / 0 B† | 838.73 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 28,539.49 ns / 0 B | 107,362.56 ns / 1,104 B | 215,704.55 ns / 3,496 B | 106,393.65 ns / 1,640 B | 103,153.34 ns / 1,104 B | 121,634.46 ns / 1,768 B |
| Stream 1,024 items, async, 5 stages | 196,487.17 ns / 0 B | 495,036.38 ns / 1,584 B | 791,215.54 ns / 4,456 B | 509,513.70 ns / 2,120 B | 485,066.70 ns / 1,584 B | 539,332.80 ns / 2,328 B |
| Stop at 1 of 16 items, sync, 5 stages | 118.17 ns / 0 B | 343.13 ns / 1,104 B | 887.49 ns / 3,496 B | 431.31 ns / 1,640 B | 357.72 ns / 1,104 B | 691.22 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 2,007.58 ns / <0.01 B | 4,609.61 ns / 1,583.35 B | 7,207.80 ns / 4,452.52 B | 4,760.79 ns / 2,119.24 B | 4,140.28 ns / 1,583.39 B | 6,265.85 ns / 2,326.95 B |
| Short-circuit at stage 1 of 3, warm | 2.08 ns / 0 B† | 5.71 ns / 0 B† | 107.29 ns / 552 B | 98.23 ns / 320 B | 36.33 ns / 0 B† | 133.13 ns / 288 B |
| Async hooks, first success in scope | 878.47 ns / 792 B | 931.27 ns / 864 B | 1,867.95 ns / 1,616 B | 1,058.41 ns / 1,136 B | 1,022.42 ns / 920 B | 925.08 ns / 1,128 B |
| Async hooks, warm success | 27.97 ns / 0 B† | 55.30 ns / 0 B† | 209.28 ns / 768 B | 151.40 ns / 320 B | 78.78 ns / 0 B† | 229.73 ns / 360 B |
| Async hooks, outer failure on first call | 5,237.74 ns / 1,656 B | 10,479.06 ns / 4,168.10 B | 8,557.44 ns / 3,712.20 B | 7,598.02 ns / 3,544.13 B | 7,962.07 ns / 3,328 B | 12,880.81 ns / 5,208.22 B |

[.NET 10 and .NET 11 results and methodology](benchmarks/README.md) · [Unrounded measurements](docs/benchmarks/2.1.0/comparison.json) · [Changelog](CHANGELOG.md) · [Report an issue](https://github.com/Htkym/zendiator/issues) · [MIT license](LICENSE)
