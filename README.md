# Zendiator

[日本語](README.ja.md) · [Upgrade from 1.x](docs/upgrading.md) · [Move from MediatR](docs/migrating-from-mediatr.md)

Zendiator generates typed request, notification and stream dispatch for .NET applications. The C# compiler checks which handlers can run, closes generic middleware for each route and generates the calls in order. The same registration API works for a single application and for separate modules.

## Install

Use .NET 10 and C# 14 or later. Install `Zendiator` in the project that calls `AddZendiator`. See [package selection](docs/release/2.0.0-release-notes.md#package-selection) for contracts, HTTP endpoints, testing and code fixes.

```sh
dotnet add package Zendiator --version 2.0.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

## Send a request

The following console application prints `42`.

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

`AddZendiator()` discovers handlers in the calling assembly. Use `AddZendiator<Commerce>()` for a separate set of routes. Both support `ScanHandlers<T>()`, explicit `AddHandler<T>()` selections and middleware. The [getting started guide](docs/getting-started.md) includes a class handler and a request transformation.

## Return a validation error

With C# 15 and .NET 11, a handler can return a union of success and error cases. In the [order API](samples/Zendiator.Sample.Api/Program.cs), a non-positive quantity returns `ValidationFailed` before the handler assigns an order number. If the union lacks that case, the generator reports `ZEN2010`.

```csharp
builder.Services.AddZendiator<Commerce>(c =>
{
    c.ScanHandlers<Commerce>();
    c.AddOpenMiddleware(typeof(PositiveQuantity<,>));
    c.UseOpenTelemetry();
});

public union OrderResult(OrderCreated, ValidationFailed, UnauthorizedError);

[Middleware]
public sealed class PositiveQuantity<TRequest, TResponse> where TRequest : struct, IQuantity
{
    private static readonly ValidationFailed Invalid = new();
    public ValidationFailed? Before(in TRequest command) => command.Quantity < 1 ? Invalid : null;
}
```

The optional `Zendiator.AspNetCore` package maps the sample's `[MapPost]` request through `app.MapZendiatorEndpoints()`. A created order returns 201, invalid input returns 400 with Problem Details and a forbidden operation returns 403. The sample also replays a serialized command and checks tracing and metrics under Native AOT.

## Choose a dispatch method

| Operation | Generated API |
| --- | --- |
| Request with a single handler | `Send` or `SendAsync` |
| Ordered results from multiple handlers | `SendAll` or `SendAllAsync` |
| Events, including base and interface subscriptions | `Publish` or `PublishAsync` |
| Read a stream and release it on early exit | `await foreach` over `StreamAsync` |
| Dispatch a deserialized request from a known set | `TrySendAsync` or `SendObjectAsync` |

Use [request and notification unions](docs/upgrading.md) for a closed set of typed inputs. The [request union sample](samples/Zendiator.Sample.RequestUnions/) sends both registration and import requests through one overload.

## Performance

The table shows the mean time and managed allocation per operation on Windows x64 with .NET 11 in Release mode. Each case ran in six fresh processes, alternating the library order. A dash indicates an unsupported workload. Small differences can fall within run-to-run variation.

| Workload | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Send, 0 stages | 0.88 ns / 0 B | 7.94 ns / 0 B | 37.01 ns / 192 B | 38.96 ns / 56 B | 30.12 ns / 0 B | 28.41 ns / 0 B |
| Send, 5 stages | 3.30 ns / 0 B | 16.28 ns / 0 B | 132.83 ns / 968 B | 83.07 ns / 496 B | 35.69 ns / 0 B | 160.17 ns / 0 B |
| Resolve again in the same scope and send, 0 stages | 26.17 ns / 0 B | 32.91 ns / 0 B | 57.72 ns / 192 B | 67.90 ns / 56 B | 52.09 ns / 0 B | 55.92 ns / 0 B |
| Resolve again in the same scope and send, 5 stages | 27.20 ns / 0 B | 37.80 ns / 0 B | 162.10 ns / 968 B | 109.31 ns / 496 B | 62.06 ns / 0 B | 178.35 ns / 0 B |
| Create a scope, send once and dispose, 5 stages | 72.13 ns / 344 B | 122.77 ns / 568 B | 208.33 ns / 1,352 B | 182.54 ns / 872 B | 575.52 ns / 1,712 B | 418.51 ns / 856 B |
| Notify 16 synchronous subscribers | 137.92 ns / 0 B | — | 865.21 ns / 4,392 B | 194.85 ns / 0 B | 158.16 ns / 0 B | 676.41 ns / 0 B |
| Stream, all 1,024 items, 5 stages, sync | 11,159.61 ns / 0 B | 88,736.20 ns / 1,104 B | 182,763.90 ns / 3,496 B | 89,633.34 ns / 1,640 B | 89,389.39 ns / 1,104 B | 106,101.77 ns / 1,768 B |
| Stream, all 1,024 items, 5 stages, async | 325,638.50 ns / 0 B | 603,249.68 ns / 1,584 B | 1,003,522.19 ns / 4,456 B | 615,719.04 ns / 2,120 B | 622,308.34 ns / 1,584 B | 685,413.60 ns / 2,328 B |
| Stream, 1 of 16 items, 5 stages, sync | 86.19 ns / 0 B | 269.65 ns / 1,104 B | 733.42 ns / 3,496 B | 351.81 ns / 1,640 B | 288.06 ns / 1,104 B | 565.40 ns / 1,768 B |
| Stream, 1 of 16 items, 5 stages, async | 838.89 ns / <0.01 B | 1,651.38 ns / 1,582.49 B | 2,879.64 ns / 4,441.13 B | 1,845.67 ns / 2,117.69 B | 1,737.02 ns / 1,581.75 B | 2,413.07 ns / 2,323.31 B |
| Short-circuit at first of 3 stages, warm | 1.55 ns / 0 B | 4.52 ns / 0 B | 88.04 ns / 552 B | 79.43 ns / 320 B | 28.74 ns / 0 B | 107.48 ns / 288 B |
| Async hooks, successful first call | 666.34 ns / 792 B | 775.06 ns / 864 B | 1,425.54 ns / 1,616 B | 885.73 ns / 1,136 B | 871.09 ns / 920 B | 782.75 ns / 1,128 B |
| Async hooks, successful warm call | 21.94 ns / 0 B | 43.63 ns / 0 B | 166.40 ns / 768 B | 116.28 ns / 320 B | 59.85 ns / 0 B | 188.10 ns / 360 B |
| Async hooks, outer hook fails on first call | 5,831.22 ns / 2,032 B | 8,334.93 ns / 4,168.24 B | 7,221.68 ns / 3,712.19 B | 6,182.15 ns / 3,544.13 B | 6,253.78 ns / 3,328 B | 9,810.03 ns / 5,208.29 B |

[.NET 10 and .NET 11 comparisons](benchmarks/README.md) · [Unrounded observations](docs/benchmarks/2.0.0/comparison.json) · [Suspending calls, stream allocations and scope costs](docs/benchmarks/2.0.0/report.md)

## Guides

- [Middleware, notifications and testing](docs/pipelines.md) · [Stream cancellation and ownership](docs/streaming.md)
- [Configuration diagnostics and execution plans](docs/diagnostics/configuration.md) · [IDE fixes and migration](src/Zendiator.CodeFixes/README.md)
- [Compatibility and Native AOT](docs/release/known-limitations.md) · [Release notes](docs/release/2.0.0-release-notes.md) · [MIT license](LICENSE)
