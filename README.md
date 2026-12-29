# Zendiator 2.2 for .NET 10 and .NET 11

[日本語](README.ja.md) · [Documentation index](llms.txt) · [NuGet](https://www.nuget.org/packages/Zendiator) · [Upgrade](docs/upgrading.md) · [Migrate from MediatR](docs/migrating-from-mediatr.md) · [Release notes](docs/release/2.2.0-release-notes.md)

Zendiator generates typed C# calls for CQRS requests, notifications and streams. Hover over `SendAsync` to see the middleware in order, follow the link to the handler, and inspect any messages it sends next. The generated code runs on .NET 10 and 11, including Native AOT.

- **Catch errors at build time.** A missing short-circuit response case triggers `ZEN2010`. The DI audit warns when parallel subscribers share a scoped dependency such as a `DbContext` (`ZEN2015`) and rejects known singleton captures (`ZEN2016`).
- **Trace an entire request.** The [execution plan](docs/diagnostics/configuration.md#execution-plan) shows HTTP routes, status codes and [cascaded deliveries](docs/pipelines.md#deliver-follow-up-messages). Enqueue outbox work inside the transaction and notify subscribers after the outer middleware succeeds.
- **Stream without a wrapper per stage.** The [pooled cursor](docs/streaming.md) fuses eligible transforms. [Pub/Sub](#track-job-progress-with-pubsub) supports keyed subscriptions, scoped cleanup and [SSE](docs/aspnetcore.md). See [measured allocations](#net-mediator-benchmarks) for the exact paths that allocate 0 B.

## Install

NuGet selects the matching `net10.0` or `net11.0` library. Use C# 14 or later. For .NET 11, use `-f net11.0` in the example below. The .NET 11 SDK also supports C# 15 `union` declarations. Add `Zendiator` to the project that registers the mediator. A console app also needs a DI container.

To try the checkout directly, [run the host or order API](samples/README.md#build-from-the-checkout).

```sh
dotnet new console -n FirstRequest -f net10.0
cd FirstRequest
dotnet add package Zendiator --version 2.2.0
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

Hover over `SendAsync` in the example to find `Add.HandleAsync`. For explicit interface implementations, the documentation links to both the implementing class and the interface method. Set `<ZendiatorEmitExecutionPlan>true</ZendiatorEmitExecutionPlan>` in your project to write `obj/ZendiatorPlan.md`.

## Track job progress with Pub/Sub

A dashboard opens after an export has started. Subscribe to the job key to get the current percentage immediately, then receive live updates.

In the console project above, add the optional package and replace `Program.cs`. Pub/Sub works independently of `AddZendiator`.

```sh
dotnet add package Zendiator.PubSub --version 2.2.0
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

| Goal | Zendiator 2.2 API |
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

## Boundaries and non-goals

Call a handler directly when one method is all you need. Use Zendiator when middleware order, fan-out, streams, outbox delivery or typed HTTP responses must stay consistent across callers.

The generator reads registrations at build time. It cannot discover handlers loaded later or prove that an arbitrary DI factory is thread-safe. Pub/Sub runs in process. Your application owns the transaction, persistent outbox and delivery retries.

## NuGet packages

| Package | Where to install it |
| --- | --- |
| [Zendiator](src/Zendiator/README.md) | Application or module that calls `AddZendiator`. Includes the runtime, generator and diagnostics. |
| [Zendiator.Abstractions](src/Zendiator.Abstractions/README.md) | Shared libraries that define messages or implement handlers. |
| [Zendiator.PubSub](src/Zendiator.PubSub/README.md) | Applications with typed or keyed subscriptions, latest-value replay or bounded streams. |
| [Zendiator.AspNetCore](src/Zendiator.AspNetCore/README.md) | Minimal APIs with HTTP routes, OpenAPI metadata and SSE. |
| [Zendiator.Testing](src/Zendiator.Testing/README.md) | Tests that run handlers with middleware and replace selected nested requests. |
| [Zendiator.CodeFixes](src/Zendiator.CodeFixes/README.md) | Projects that need Roslyn code actions for missing handlers or migration from MediatR or 1.x. |

### Optional integrations

Use [ZenValidation.Zendiator](https://www.nuget.org/packages/ZenValidation.Zendiator) for request validation, [ZenValidation.Zendiator.PubSub](https://www.nuget.org/packages/ZenValidation.Zendiator.PubSub) for topic validation, or [ZenMapper.Zendiator](https://www.nuget.org/packages/ZenMapper.Zendiator) to map responses and streams. Install only the adapters you use.

## ASP.NET Core Minimal APIs and Native AOT

The [order API](samples/Zendiator.Sample.Api/Program.cs) maps `[MapPost("/api/orders")]` with `app.MapZendiatorEndpoints()`. A validation stage rejects a nonpositive quantity before the handler allocates an order number. The response union selects 201, 400 or 403. A missing validation case produces `ZEN2010` at build time.

The [integration guide](docs/aspnetcore.md) shows how to replay an outbox message with System.Text.Json and collect OpenTelemetry traces and metrics. Check [Native AOT requirements](docs/release/known-limitations.md#native-aot) before publishing.

## .NET mediator benchmarks

### Calls and allocations in 2.2.0

The direct call and `SendAsync` return the same response union. Both allocate 24 B to box its success value. Each stream reads 1,024 synchronously available items, adds one at five stages and checks the sum. Pub/Sub measurements exclude HTTP and SSE.

These Windows x64 Release measurements used logical CPUs 0–3 on an Intel Core Ultra 7 258V with other work on the host. Twelve pairs alternated launch order between 2.1.0 and the 2.2.0 candidate. The tables show median time, interquartile range and managed bytes per operation after warmup.

#### .NET 10.0.16

| Operation | Median | Interquartile range | Allocated |
| --- | ---: | ---: | ---: |
| Response union, direct handler call | 2.79 ns | 2.59–2.91 ns | 24 B |
| Same response via SendAsync | 30.43 ns | 28.82–31.72 ns | 24 B |
| Create and send a generated request union | 1.25 ns | 1.20–1.28 ns | 0 B |
| Create and send an InlineUnion | 1.24 ns | 1.20–1.28 ns | 0 B |
| Five handwritten async iterators, 1,024 items | 101,415.11 ns | 99,145.21–103,506.93 ns | 936 B |
| StreamAsync with five fused maps, 1,024 items | 5,513.36 ns | 5,114.72–5,804.55 ns | 0 B |
| Publish to 16 subscribers, synchronous completion | 23.74 ns | 23.55–25.44 ns | 0 B |
| Publish to four subscribers by string key | 10.73 ns | 10.18–11.02 ns | 0 B |
| Subscribe, publish and dispose | 38.58 ns | 37.64–40.22 ns | 0 B |

#### .NET 11.0.1

| Operation | Median | Interquartile range | Allocated |
| --- | ---: | ---: | ---: |
| Response union, direct handler call | 2.71 ns | 2.58–3.00 ns | 24 B |
| Same response via SendAsync | 30.34 ns | 29.78–31.85 ns | 24 B |
| Create and send a generated request union | 1.28 ns | 1.19–1.33 ns | 0 B |
| Create and send an InlineUnion | 1.26 ns | 1.20–1.33 ns | 0 B |
| Five handwritten async iterators, 1,024 items | 98,590.60 ns | 93,738.57–102,150.07 ns | 936 B |
| StreamAsync with five fused maps, 1,024 items | 5,323.52 ns | 5,149.21–5,605.69 ns | 0 B |
| Publish to 16 subscribers, synchronous completion | 23.73 ns | 22.90–26.07 ns | 0 B |
| Publish to four subscribers by string key | 9.89 ns | 9.73–10.24 ns | 0 B |
| Subscribe, publish and dispose | 39.44 ns | 38.53–42.93 ns | 0 B |

[Stream and Pub/Sub workloads](benchmarks/Zendiator.V21Benchmarks/) · [Response union handler](benchmarks/UnionComparison/Messages.cs) · [Control code and individual measurements](docs/benchmarks/2.2.0/direct.md)

### Six-library comparison for 2.2.0

BenchmarkDotNet ran each available case in six fresh processes, alternating the library order. Each cell shows mean time and managed bytes per operation. A dagger (†) marks ties for the lowest allocation before rounding. A dash (—) marks an unavailable workload.

#### .NET 10.0.16 · Zendiator 2.2.0

| Workload | Zendiator 2.2.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.40 ns / 0 B† | 9.01 ns / 0 B† | 41.04 ns / 200 B | 41.60 ns / 64 B | 30.00 ns / 0 B† | 31.33 ns / 0 B† |
| SendAsync, 5 stages | 4.59 ns / 0 B† | 17.46 ns / 0 B† | 144.88 ns / 1,016 B | 93.15 ns / 544 B | 43.53 ns / 0 B† | 163.66 ns / 0 B† |
| Resolve again and send, 0 stages | 28.18 ns / 0 B† | 40.22 ns / 0 B† | 64.95 ns / 200 B | 75.28 ns / 64 B | 57.26 ns / 0 B† | 73.30 ns / 0 B† |
| Resolve again and send, 5 stages | 37.18 ns / 0 B† | 51.34 ns / 0 B† | 178.70 ns / 1,016 B | 128.71 ns / 544 B | 65.86 ns / 0 B† | 201.11 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 79.94 ns / 344 B | 138.03 ns / 568 B | 232.30 ns / 1,400 B | 185.99 ns / 920 B | 619.62 ns / 1,712 B | 328.53 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 150.63 ns / 0 B† | — | 1,007.71 ns / 4,784 B | 215.69 ns / 0 B† | 176.42 ns / 0 B† | 781.38 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 27,222.64 ns / 0 B | 98,172.79 ns / 1,104 B | 197,288.32 ns / 3,592 B | 99,053.57 ns / 1,688 B | 100,834.31 ns / 1,104 B | 121,024.79 ns / 1,808 B |
| Stream 1,024 items, async, 5 stages | 187,034.96 ns / 0 B | 613,641.26 ns / 1,584 B | 1,082,049.64 ns / 4,552 B | 619,302.48 ns / 2,168 B | 614,634.40 ns / 1,584 B | 677,810.63 ns / 2,368 B |
| Stop at 1 of 16 items, sync, 5 stages | 130.12 ns / 0 B | 409.78 ns / 1,104 B | 934.90 ns / 3,592 B | 404.28 ns / 1,688 B | 412.20 ns / 1,104 B | 811.23 ns / 1,808 B |
| Stop at 1 of 16 items, async, 5 stages | 1,133.60 ns / <0.01 B | 2,523.60 ns / 1,582.67 B | 4,439.86 ns / 4,542.84 B | 2,112.80 ns / 2,166.52 B | 2,908.62 ns / 1,582.45 B | 4,148.59 ns / 2,365.42 B |
| Short-circuit at stage 1 of 3, warm | 3.05 ns / 0 B† | 6.98 ns / 0 B† | 100.52 ns / 584 B | 93.61 ns / 352 B | 31.21 ns / 0 B† | 119.05 ns / 312 B |
| Async hooks, first success in scope | 703.10 ns / 792 B | 805.80 ns / 864 B | 1,679.59 ns / 1,648 B | 1,292.23 ns / 1,168 B | 934.82 ns / 920 B | 1,270.80 ns / 1,152 B |
| Async hooks, warm success | 24.38 ns / 0 B† | 52.49 ns / 0 B† | 233.59 ns / 800 B | 140.55 ns / 352 B | 72.79 ns / 0 B† | 210.55 ns / 384 B |
| Async hooks, outer failure on first call | 5,367.25 ns / 1,656 B | 10,256.14 ns / 4,168.28 B | 8,982.05 ns / 3,744.19 B | 8,336.52 ns / 3,576.30 B | 7,867.03 ns / 3,328 B | 11,785.24 ns / 5,232.27 B |

#### .NET 11.0.1 · Zendiator 2.2.0

| Workload | Zendiator 2.2.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.02 ns / 0 B† | 9.59 ns / 0 B† | 44.09 ns / 192 B | 46.35 ns / 56 B | 34.20 ns / 0 B† | 33.92 ns / 0 B† |
| SendAsync, 5 stages | 3.92 ns / 0 B† | 16.91 ns / 0 B† | 166.26 ns / 968 B | 99.26 ns / 496 B | 40.71 ns / 0 B† | 173.83 ns / 0 B† |
| Resolve again and send, 0 stages | 28.81 ns / 0 B† | 40.31 ns / 0 B† | 76.01 ns / 192 B | 79.00 ns / 56 B | 62.83 ns / 0 B† | 74.82 ns / 0 B† |
| Resolve again and send, 5 stages | 34.97 ns / 0 B† | 49.81 ns / 0 B† | 227.80 ns / 968 B | 148.92 ns / 496 B | 76.23 ns / 0 B† | 250.83 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 123.58 ns / 344 B | 166.08 ns / 568 B | 365.93 ns / 1,352 B | 258.87 ns / 872 B | 746.81 ns / 1,712 B | 627.50 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 186.60 ns / 0 B† | — | 1,114.61 ns / 4,392 B | 285.43 ns / 0 B† | 251.40 ns / 0 B† | 922.69 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 31,935.04 ns / 0 B | 113,862.93 ns / 1,104 B | 234,686.89 ns / 3,496 B | 119,142.20 ns / 1,640 B | 125,101.82 ns / 1,104 B | 131,144.05 ns / 1,768 B |
| Stream 1,024 items, async, 5 stages | 481,391.85 ns / 1.71 B | 829,162.13 ns / 1,584 B | 1,364,223.72 ns / 4,456 B | 892,390.52 ns / 2,120 B | 1,057,772.12 ns / 1,584 B | 836,226.39 ns / 2,337.33 B |
| Stop at 1 of 16 items, sync, 5 stages | 131.58 ns / 0 B | 432.90 ns / 1,104 B | 940.58 ns / 3,496 B | 498.78 ns / 1,640 B | 380.46 ns / 1,104 B | 748.64 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 2,002.35 ns / <0.01 B | 2,912.28 ns / 1,583.02 B | 10,875.92 ns / 4,447.25 B | 7,889.57 ns / 2,118.24 B | 3,084.31 ns / 1,583.07 B | 3,852.83 ns / 2,325.25 B |
| Short-circuit at stage 1 of 3, warm | 2.31 ns / 0 B† | 6.73 ns / 0 B† | 119.77 ns / 552 B | 106.99 ns / 320 B | 35.95 ns / 0 B† | 172.57 ns / 288 B |
| Async hooks, first success in scope | 868.61 ns / 792 B | 925.42 ns / 864 B | 1,801.52 ns / 1,616 B | 1,131.05 ns / 1,136 B | 1,051.38 ns / 920 B | 1,044.27 ns / 1,128 B |
| Async hooks, warm success | 26.37 ns / 0 B† | 52.17 ns / 0 B† | 229.75 ns / 768 B | 163.26 ns / 320 B | 85.15 ns / 0 B† | 253.72 ns / 360 B |
| Async hooks, outer failure on first call | 5,683.44 ns / 1,656 B | 10,879.90 ns / 4,168.30 B | 8,772.54 ns / 3,712.28 B | 7,822.47 ns / 3,544.21 B | 8,433.53 ns / 3,328 B | 12,165.82 ns / 5,208.32 B |

[.NET 10 and .NET 11 results and methodology](benchmarks/README.md) · [Unrounded measurements](docs/benchmarks/2.2.0/comparison.json) · [Changelog](CHANGELOG.md) · [Report an issue](https://github.com/Htkym/zendiator/issues) · [MIT license](LICENSE)
