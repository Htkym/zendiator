# Zendiator

[日本語](README.ja.md)

Zendiator is a source-generated in-process mediator library for .NET and C#. It implements the mediator pattern with typed dispatch and build-time registration code for `Microsoft.Extensions.DependencyInjection`. Zendiator supports named request unions on .NET 11 with C# 15. You can adopt it as a MediatR alternative one request at a time. [MediatR migration guide](docs/migrating-from-mediatr.md)

Ordinary requests, notifications and streams work with .NET 10 and C# 14.

## Named request unions

Register a union once with `RequestUnion<TUnion>()` in a named `AddZendiator<TComposition>` configuration. In that composition, configure a typed asynchronous route for each public, nonnullable case. The cases must be disjoint and share a result type.

Pass the union value to the usual `SendAsync`. The generated overload dispatches the contained case to its registered typed handler through any configured pipeline stages. This gives callers one typed entry point for a fixed set of requests.

In the sample, `RegistrationRequest` can hold either a `RegisterHousehold` or an `ImportHousehold` request. [Runnable .NET 11 sample](samples/Zendiator.Sample.RequestUnions/) · [1.1.0 release](https://github.com/Htkym/zendiator/releases/tag/v1.1.0)

```csharp
var services = new ServiceCollection();
services.AddZendiator<App>(static configuration =>
{
    configuration.RequestUnion<RegistrationRequest>();
    configuration.Handlers<RegisterHousehold>(DispatchFamily.SendAsync, typeof(RegisterHouseholdHandler));
    configuration.Handlers<ImportHousehold>(DispatchFamily.SendAsync, typeof(ImportHouseholdHandler));
    configuration.Pipeline<ImportHousehold>(DispatchFamily.SendAsync, Stage.Hook<TrimImportedName>());
});

await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

RegistrationRequest request = new RegisterHousehold("Ada");
Print(await mediator.SendAsync(request));
```

[Send your first request](#send-your-first-request) · [Native AOT configurations verified on Windows x64](docs/release/known-limitations.md#native-aot-and-dispatch-boundaries)

## Performance

We measured the same 14 workloads on .NET 10 and .NET 11 in Release with default JIT. Each table gives the forward and reverse execution orders equal weight. The results are point estimates of mean time and allocated bytes per operation.

### .NET 10.0.14

| Workload | Zendiator 1.1.0 | Immediate.Handlers 4.3.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
|---|---:|---:|---:|---:|---:|---:|
| Send, 0 stages | 1.87 ns/op / 0 B/op | 9.66 ns/op / 0 B/op | 42.16 ns/op / 200 B/op | 45.89 ns/op / 64 B/op | 30.70 ns/op / 0 B/op | 31.71 ns/op / 0 B/op |
| Send, 5 stages | 6.01 ns/op / 0 B/op | 17.00 ns/op / 0 B/op | 151.57 ns/op / 1,016 B/op | 94.64 ns/op / 544 B/op | 39.08 ns/op / 0 B/op | 170.68 ns/op / 0 B/op |
| Resolve again in the same scope and send, 0 stages | 32.15 ns/op / 0 B/op | 40.69 ns/op / 0 B/op | 67.86 ns/op / 200 B/op | 86.95 ns/op / 64 B/op | 56.11 ns/op / 0 B/op | 68.23 ns/op / 0 B/op |
| Resolve again in the same scope and send, 5 stages | 45.08 ns/op / 0 B/op | 56.56 ns/op / 0 B/op | 188.21 ns/op / 1,016 B/op | 140.23 ns/op / 544 B/op | 68.84 ns/op / 0 B/op | 209.52 ns/op / 0 B/op |
| Create a scope, send once and dispose, 5 stages | 111.88 ns/op / 560 B/op | 138.90 ns/op / 568 B/op | 301.72 ns/op / 1,400 B/op | 207.96 ns/op / 920 B/op | 768.95 ns/op / 1,712 B/op | 413.59 ns/op / 856 B/op |
| Notify 16 synchronous subscribers | 132.19 ns/op / 0 B/op | N/A | 1,259.98 ns/op / 4,784 B/op | 215.36 ns/op / 0 B/op | 183.59 ns/op / 0 B/op | 854.54 ns/op / 0 B/op |
| Stream, all 1,024 items, 5 stages, sync | 13,413.96 ns/op / 928 B/op | 111,922.76 ns/op / 1,105 B/op | 200,448.54 ns/op / 3,594 B/op | 119,618.27 ns/op / 1,690 B/op | 110,877.93 ns/op / 1,105 B/op | 123,011.08 ns/op / 1,808 B/op |
| Stream, all 1,024 items, 5 stages, async | 162,633.40 ns/op / 1,586 B/op | 278,679.04 ns/op / 1,754 B/op | 563,010.41 ns/op / 4,725 B/op | 266,700.60 ns/op / 2,339 B/op | 268,451.37 ns/op / 1,755 B/op | 357,104.59 ns/op / 2,538.5 B/op |
| Stream, 1 of 16 items, 5 stages, sync | 316.08 ns/op / 928 B/op | 337.91 ns/op / 1,104 B/op | 975.99 ns/op / 3,592 B/op | 440.55 ns/op / 1,688 B/op | 373.98 ns/op / 1,104 B/op | 770.00 ns/op / 1,808 B/op |
| Stream, 1 of 16 items, 5 stages, async | 2,168.64 ns/op / 1,256 B/op | 2,486.98 ns/op / 1,752 B/op | 3,783.40 ns/op / 4,720 B/op | 2,625.07 ns/op / 2,336 B/op | 2,529.56 ns/op / 1,752 B/op | 3,207.54 ns/op / 2,536 B/op |
| Short-circuit at first of 3 stages, warm | 4.36 ns/op / 0 B/op | 4.91 ns/op / 0 B/op | 94.39 ns/op / 704 B/op | 60.59 ns/op / 496 B/op | 31.61 ns/op / 0 B/op | 61.55 ns/op / 384 B/op |
| Async hooks, successful first call | 873.76 ns/op / 448 B/op | 1,350.41 ns/op / 504 B/op | 1,308.76 ns/op / 1,352 B/op | 1,450.38 ns/op / 872 B/op | 1,124.43 ns/op / 560 B/op | 1,882.40 ns/op / 856 B/op |
| Async hooks, successful warm call | 31.83 ns/op / 0 B/op | 50.42 ns/op / 0 B/op | 553.02 ns/op / 944 B/op | 517.12 ns/op / 496 B/op | 68.40 ns/op / 0 B/op | 539.21 ns/op / 480 B/op |
| Async hooks, outer hook fails on first call | 4,808.26 ns/op / 1,680 B/op | 9,587.27 ns/op / 3,808 B/op | 8,985.56 ns/op / 3,416 B/op | 8,469.66 ns/op / 3,216 B/op | 7,950.47 ns/op / 2,968 B/op | 12,027.94 ns/op / 4,872 B/op |

### .NET 11.0.0

| Workload | Zendiator 1.1.0 | Immediate.Handlers 4.3.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
|---|---:|---:|---:|---:|---:|---:|
| Send, 0 stages | 1.35 ns/op / 0 B/op | 8.96 ns/op / 0 B/op | 42.52 ns/op / 192 B/op | 43.23 ns/op / 56 B/op | 32.66 ns/op / 0 B/op | 33.47 ns/op / 0 B/op |
| Send, 5 stages | 5.58 ns/op / 0 B/op | 17.68 ns/op / 0 B/op | 146.31 ns/op / 968 B/op | 91.60 ns/op / 496 B/op | 38.47 ns/op / 0 B/op | 172.07 ns/op / 0 B/op |
| Resolve again in the same scope and send, 0 stages | 32.86 ns/op / 0 B/op | 40.55 ns/op / 0 B/op | 66.94 ns/op / 192 B/op | 74.63 ns/op / 56 B/op | 62.51 ns/op / 0 B/op | 67.78 ns/op / 0 B/op |
| Resolve again in the same scope and send, 5 stages | 35.33 ns/op / 0 B/op | 53.23 ns/op / 0 B/op | 189.44 ns/op / 968 B/op | 132.93 ns/op / 496 B/op | 68.89 ns/op / 0 B/op | 207.55 ns/op / 0 B/op |
| Create a scope, send once and dispose, 5 stages | 121.99 ns/op / 560 B/op | 151.55 ns/op / 568 B/op | 261.59 ns/op / 1,352 B/op | 223.52 ns/op / 872 B/op | 641.77 ns/op / 1,712 B/op | 476.41 ns/op / 856 B/op |
| Notify 16 synchronous subscribers | 153.33 ns/op / 0 B/op | N/A | 1,214.13 ns/op / 4,392 B/op | 268.13 ns/op / 0 B/op | 225.49 ns/op / 0 B/op | 932.03 ns/op / 0 B/op |
| Stream, all 1,024 items, 5 stages, sync | 15,538.17 ns/op / 928 B/op | 122,330.49 ns/op / 1,104.25 B/op | 238,457.20 ns/op / 3,498.25 B/op | 121,508.98 ns/op / 1,641 B/op | 117,097.23 ns/op / 1,105.25 B/op | 137,755.77 ns/op / 1,768.5 B/op |
| Stream, all 1,024 items, 5 stages, async | 187,657.38 ns/op / 1,577.5 B/op | 348,293.26 ns/op / 1,754.75 B/op | 612,796.47 ns/op / 4,630 B/op | 354,806.01 ns/op / 2,292 B/op | 330,466.29 ns/op / 1,757.25 B/op | 373,062.62 ns/op / 2,499.25 B/op |
| Stream, 1 of 16 items, 5 stages, sync | 318.41 ns/op / 928 B/op | 357.92 ns/op / 1,104 B/op | 925.93 ns/op / 3,496 B/op | 455.65 ns/op / 1,640 B/op | 357.40 ns/op / 1,104 B/op | 728.46 ns/op / 1,768 B/op |
| Stream, 1 of 16 items, 5 stages, async | 3,579.32 ns/op / 1,256 B/op | 4,168.22 ns/op / 1,752 B/op | 5,763.09 ns/op / 4,624 B/op | 4,444.29 ns/op / 2,288 B/op | 4,463.59 ns/op / 1,752 B/op | 4,868.46 ns/op / 2,496 B/op |
| Short-circuit at first of 3 stages, warm | 4.62 ns/op / 0 B/op | 5.55 ns/op / 0 B/op | 102.27 ns/op / 672 B/op | 65.81 ns/op / 464 B/op | 34.39 ns/op / 0 B/op | 72.17 ns/op / 360 B/op |
| Async hooks, successful first call | 947.91 ns/op / 448 B/op | 1,063.97 ns/op / 504 B/op | 1,454.53 ns/op / 1,312 B/op | 1,268.92 ns/op / 776 B/op | 1,207.28 ns/op / 560 B/op | 1,409.94 ns/op / 824 B/op |
| Async hooks, successful warm call | 38.51 ns/op / 0 B/op | 53.78 ns/op / 0 B/op | 667.17 ns/op / 912 B/op | 591.66 ns/op / 464 B/op | 78.57 ns/op / 0 B/op | 621.67 ns/op / 456 B/op |
| Async hooks, outer hook fails on first call | 5,592.44 ns/op / 1,850 B/op | 10,048.00 ns/op / 3,808 B/op | 8,483.61 ns/op / 3,352 B/op | 7,438.69 ns/op / 3,184 B/op | 7,456.74 ns/op / 2,968 B/op | 12,106.60 ns/op / 4,848 B/op |

`N/A` denotes the inapplicable Immediate.Handlers notification result. [Benchmark setup and run evidence](benchmarks/README.md) · [Comparison data (JSON)](docs/benchmarks/1.1.0/comparison.json)

## Install

Add the following NuGet packages to your application.

```shell
dotnet add package Zendiator --version 1.1.0
dotnet add package Microsoft.Extensions.DependencyInjection --version 10.0.0
```

The `Zendiator` package includes the source generator. A project that only defines shared requests and handler contracts can reference `Zendiator.Abstractions` alone. Keep both packages at the same version across the application.

## Send your first request

Put this code in `Program.cs` in a console app. It prints `Hello, Ada`.

```csharp
using GettingStarted.Generated.App;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.DependencyInjection;

namespace GettingStarted;

public static class Program
{
    public static async Task Main()
    {
        var services = new ServiceCollection();
        services.AddZendiator<App>(c =>
            c.Handlers<Greet>(DispatchFamily.SendAsync, typeof(GreetHandler)));

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Console.WriteLine(await mediator.SendAsync(new Greet("Ada")));
    }
}

[ZendiatorComposition("gettingStarted")]
public sealed class App;

public sealed record Greet(string Name) : IRequest<string>;

[Handler]
public sealed class GreetHandler : IRequestHandler<Greet, string>
{
    public ValueTask<string> HandleAsync(Greet request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new($"Hello, {request.Name}");
    }
}
```

The generated `IZendiator` exposes a typed method for each request. Register a `Pipeline` when you want hooks or middleware to run in a particular order. Keep the DI scope alive until the request finishes and, for streams, until the enumerator has been disposed. [Getting started](docs/getting-started.md) · [Runnable sample](samples/Zendiator.Sample.GettingStarted/)

## Choose a dispatch method

| To… | Use |
|---|---|
| Return one result | `Send` or `SendAsync` |
| Collect results from multiple handlers | `SendAll` or `SendAllAsync` |
| Notify subscribers in order | `PublishAsync` with assembly-based registration |
| Read a stream item by item | `await foreach` over `StreamAsync` |

Use a named composition like `AddZendiator<App>` for an explicit Send or Stream pipeline. To send requests and publish notifications from the same mediator, register the message and handler assemblies with `AddZendiator`. [Send and Publish example](docs/getting-started.md#send-a-request-and-publish-a-notification)

## Guides

- [Stream handlers, cancellation and early exit](docs/streaming.md)
- [Move from MediatR](docs/migrating-from-mediatr.md) · [Upgrade Zendiator](docs/upgrading.md)
- [DI lifetimes, compatibility and Native AOT support](docs/release/known-limitations.md)
- [Configuration diagnostics](docs/diagnostics/configuration.md) · [IDE fixes for missing handler attributes](src/Zendiator.CodeFixes/README.md)

[Release notes](docs/release/1.1.0-release-notes.md) · [MIT license](LICENSE)
