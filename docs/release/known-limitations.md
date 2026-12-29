# Zendiator 2.2 compatibility and runtime limits

[Release notes](2.2.0-release-notes.md) · [Upgrade from earlier versions](../upgrading.md) · [Diagnostics](../diagnostics/configuration.md)

## Build requirements

| Feature | Minimum or required setup |
| --- | --- |
| Requests, middleware, notifications and streams | .NET 10 and C# 14 |
| C# `union` syntax and the order API sample | .NET 11 and C# 15 |
| Building this repository | A .NET 11 SDK matching [global.json](../../global.json). Install the .NET 10 runtime for `net10.0` programs. |
| Generator and interceptors | Reference `Zendiator` in the project with the registration call. Preserve `Zendiator.Generated.Interceptors` in `InterceptorsNamespaces`. |
| Shared message libraries | `Zendiator.Abstractions` with the same major and minor version as the runtime |

## Registration and lifetime limits

Use direct registration calls. Pass an unconditional lambda containing supported configuration methods or property assignments. Runtime choices cannot add new overloads. Give each composition a unique generated namespace and a consistent set of registrations.

Scans find accessible attributed types and static methods. Select a constructed generic handler explicitly. The generator needs an accessible constructor for services it creates. Register custom factories before `AddZendiator`. A DI override can change the effective lifetime shown in the execution plan.

The generator checks the structure of local service types. Constructor side effects and mutable static data can make sharing inappropriate. Choose an explicit lifetime in such cases. [Registration and lifetime reference](../dispatch.md)

## Dispatch and unions

- `SendObjectAsync` and `TrySendAsync` match exact, registered, boxable request types. An unregistered derived type cannot use a base entry. Conversion to `object` can box requests and results.
- For a hand-written union, declare the type and its cases as `public`. Use disjoint, non-nullable classes or non-ref structs with compatible routes and results. An empty input throws `ArgumentException`. Custom union constructors must agree with `Value`. Build-time checks cannot prove arbitrary constructor behavior.
- A standard C# 15 union can box a struct case. On .NET 10 and 11, [`GenerateRequestUnion` and `InlineUnion`](../unions.md) use typed storage. The attribute accepts two to eight cases. Reading `Value` as `object` can still box a struct. See [C# non-boxing access](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/union#non-boxing-access-pattern) and the [measured types](../../benchmarks/Zendiator.V2Benchmarks/Scenarios.cs).

## Streaming and cancellation

Only one operation may run at a time per enumerator. Await each `ValueTask` once. Keep the DI scope open through asynchronous disposal. An enumerator copy shares the same cursor. Distinct enumerations are independent. Do not retain the combined cancellation token after enumeration.

The steady-state allocation measurements cover warmed typed cursors with compatible producers. Pool misses, overlapping enumerations, cancellation, exceptions, interface conversions and user code may allocate. The [producer attribute](../pooled-producer.md) is experimental in 2.x. [Stream ownership](../streaming.md) · [Allocation evidence](../benchmarks/2.0.0/report.md#how-to-interpret-zero-allocation)

## HTTP and telemetry

The endpoint adapter maps GET, DELETE, POST, PUT, PATCH and SSE. Register each method and path once. Include each request and successful response type in the JSON context. Check [route groups and copied attributes](../aspnetcore.md#group-endpoints-and-apply-authorization) before deployment. Configure authentication and authorization in ASP.NET Core. The generated 403 response represents an outcome of dispatch.

Outbox messages use the concrete type name as a discriminator. Names must be unique under the base contract. Register the generated modifier and use [System.Text.Json metadata mode](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/polymorphism#additional-polymorphic-serialization-details). Plan a data migration before changing persisted command names.

`UseOpenTelemetry()` requires a listener on the `Zendiator` activity source to activate instrumentation. A meter listener alone leaves it disabled. Exporters, listeners and loggers can allocate. See [the order API guide](../aspnetcore.md).

## Dynamic events

[Pub/Sub](../pubsub.md) stays within the process. Choose topic lifetimes and keys to enforce application isolation. Configure replay only for a bounded set of keys. The application owns durable outbox storage and retry policy.

## Native AOT

The generator constructs closed generic middleware for known routes, including value-type requests. Application code, dependencies and serializers must also support trimming and Native AOT.

Use PowerShell 7 and a staged local feed containing the 2.2.0 archives. Run the commands on the target host, from the repository root. The scripts select the host runtime identifier.

| Host | Native prerequisites |
| --- | --- |
| Windows x64 | MSVC C++ build tools and Windows SDK |
| Linux | Clang and the zlib development headers |
| macOS | Xcode command line tools and a terminal, PowerShell and .NET SDK matching the target architecture |

```powershell
pwsh -NoProfile -File ./scripts/Test-V2Native.ps1 -PackagesDir ./artifacts/packages -PackageVersion 2.2.0
pwsh -NoProfile -File ./scripts/aot-matrix-test.ps1 -PackagesDir ./artifacts/packages -PackageVersion 2.2.0
```

[The .NET 11 API check](../../scripts/Test-V2Native.ps1) verifies repeated builds and the execution plan. It publishes and runs the native order API and checks outbox replay, value-type middleware, HTTP responses, tracing and metrics. A successful run prints `PASS outbox` followed by its counts.

[The .NET 10 matrix](../../scripts/aot-matrix-test.ps1) exercises DI registration and assembly scanning. Install the .NET 10 runtime for the managed controls. A successful publish alone does not verify a native executable. Run it on each supported host.
