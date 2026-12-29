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

[Stream and Pub/Sub workloads](benchmarks/Zendiator.V21Benchmarks/) · [Response union handler](benchmarks/UnionComparison/Messages.cs)

### Six-library comparison for 2.1.0

These BenchmarkDotNet tables retain the published 2.1.0 results. Each cell shows mean time and managed bytes per operation. A dagger (†) marks ties for the lowest allocation before rounding. A dash (—) marks an unavailable workload.

#### .NET 10.0.16 · Zendiator 2.1.0

| Workload | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.79 ns / 0 B† | 10.53 ns / 0 B† | 53.38 ns / 200 B | 49.93 ns / 64 B | 33.61 ns / 0 B† | 36.23 ns / 0 B† |
| SendAsync, 5 stages | 5.13 ns / 0 B† | 21.24 ns / 0 B† | 164.30 ns / 1,016 B | 103.42 ns / 544 B | 48.75 ns / 0 B† | 216.81 ns / 0 B† |
| Resolve again and send, 0 stages | 30.32 ns / 0 B† | 47.65 ns / 0 B† | 75.92 ns / 200 B | 96.91 ns / 64 B | 66.17 ns / 0 B† | 75.28 ns / 0 B† |
| Resolve again and send, 5 stages | 41.83 ns / 0 B† | 57.86 ns / 0 B† | 207.12 ns / 1,016 B | 142.27 ns / 544 B | 73.33 ns / 0 B† | 218.12 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 86.30 ns / 344 B | 147.51 ns / 568 B | 250.08 ns / 1,400 B | 204.40 ns / 920 B | 627.56 ns / 1,712 B | 384.78 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 180.19 ns / 0 B† | — | 1,146.39 ns / 4,784 B | 240.21 ns / 0 B† | 201.25 ns / 0 B† | 3,073.01 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 29,383.46 ns / 0 B | 118,850.69 ns / 1,104 B | 208,922.17 ns / 3,592 B | 105,822.76 ns / 1,688 B | 107,883.94 ns / 1,104 B | 126,825.39 ns / 1,808 B |
| Stream 1,024 items, async, 5 stages | 147,520.90 ns / 0 B | 481,810.08 ns / 1,584 B | 834,398.20 ns / 4,552 B | 523,167.07 ns / 2,168 B | 599,379.34 ns / 1,584 B | 537,400.43 ns / 2,378.67 B |
| Stop at 1 of 16 items, sync, 5 stages | 115.66 ns / 0 B | 328.61 ns / 1,104 B | 907.08 ns / 3,592 B | 465.95 ns / 1,688 B | 364.49 ns / 1,104 B | 703.27 ns / 1,808 B |
| Stop at 1 of 16 items, async, 5 stages | 1,383.01 ns / <0.01 B | 2,897.60 ns / 1,583.00 B | 4,770.92 ns / 4,542.27 B | 3,577.60 ns / 2,164.55 B | 2,595.84 ns / 1,582.34 B | 3,836.58 ns / 2,364.15 B |
| Short-circuit at stage 1 of 3, warm | 2.44 ns / 0 B† | 6.21 ns / 0 B† | 114.41 ns / 584 B | 95.96 ns / 352 B | 35.20 ns / 0 B† | 135.62 ns / 312 B |
| Async hooks, first success in scope | 822.86 ns / 792 B | 928.62 ns / 864 B | 1,978.65 ns / 1,648 B | 1,634.15 ns / 1,168 B | 1,148.23 ns / 920 B | 1,680.13 ns / 1,152 B |
| Async hooks, warm success | 27.40 ns / 0 B† | 63.91 ns / 0 B† | 219.76 ns / 800 B | 154.98 ns / 352 B | 91.20 ns / 0 B† | 259.31 ns / 384 B |
| Async hooks, outer failure on first call | 6,221.84 ns / 1,656 B | 11,726.39 ns / 4,168.20 B | 12,651.39 ns / 3,744.29 B | 8,186.59 ns / 3,576.21 B | 8,338.17 ns / 3,328 B | 13,482.79 ns / 5,232.28 B |

#### .NET 11.0.1 · Zendiator 2.1.0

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
