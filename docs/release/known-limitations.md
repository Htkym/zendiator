# Zendiator 2.0 runtime and build boundaries

## Registration

Reference the runtime in the project containing the registration call. It supplies the generator and build assets. Contract projects can reference only Zendiator.Abstractions. The major and minor versions must agree.

The generator reads direct registration calls, simple assignment statements, unconditional registrations and supported predicates. A run-time branch cannot introduce a new route. Use a marker per composition and keep its registrations consistent. Markers that generate the same interface namespace must be renamed or moved. Use a direct, accessible constructor for generated services. Register custom factories before AddZendiator. Only declare a singleton when its dependencies are safe to share.

Assembly scans see accessible attributed types and methods. Select concrete generic handlers explicitly. Open middleware uses request and response type arguments in that order. The generator emits closed types for each applicable route, including value types. A middleware's own reflection, dynamic code and serialization requirements still apply under Native AOT.

## Dispatch and unions

Use a concrete request for typed dispatch. SendObjectAsync and TrySendAsync use a bounded type switch. They support registered, boxable request types. Neither loads a handler by name. Converting a struct request or result to object can box it. Dispatching a derived runtime type through an unregistered base entry is rejected.

Use the .NET 11 SDK and C# 15 for the union syntax. Request union cases must be disjoint, non-nullable and share a dispatch family and a compatible result. An uninitialized request union is invalid. A custom producer is responsible for making its constructors and Value agree. Source and metadata validation cannot establish arbitrary constructor behavior.

A response union can short-circuit a typed pipeline without throwing. The compiler's standard union representation boxes a struct case. To avoid this allocation, supply a custom union that stores the value directly and uses HasValue and TryGetValue for typed pattern matching. Accessing its object-valued Value property may still box. See [C# union storage and non-boxing access](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/union#non-boxing-access-pattern) and the [measured cases](../../benchmarks/Zendiator.V2Benchmarks/Scenarios.cs).

## Stream ownership and use

Use one outstanding operation per enumerator, consume each ValueTask once, and keep the scope alive through asynchronous disposal. Distinct enumerations have independent cursors. An enumerator copy shares the same lease. Do not retain the combined cancellation token after the operation.

The steady-state allocation results apply to warmed, reusable typed cursors with compatible producers. Pool misses, concurrent operations, exceptional completion, type erasure, fallback iterators and allocations inside user code are outside that bound. See [streaming](../streaming.md).

## HTTP and telemetry

Add Zendiator.AspNetCore for generated POST routes. Map each path once. Include the request and successful payload types in a source-generated JSON context. For outbox replay, mark a partial base contract with GenerateRequestJsonPolymorphism, set `GenerationMode = JsonSourceGenerationMode.Metadata` on its JsonSerializable attribute, add every concrete type to the context and register the generated modifier. [System.Text.Json polymorphism requires metadata mode](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/polymorphism#additional-polymorphic-serialization-details). Discriminator names must be unique. Renaming a persisted command requires a data migration.

The endpoint adapter recognizes response names ending in Created, ValidationFailed and UnauthorizedError. Other payloads use status 200. A void result uses 204. Install authentication and authorization in the application. Returning a forbidden result alone does not authenticate a caller.

UseOpenTelemetry uses the Zendiator ActivitySource as the switch for tracing, histogram measurements and structured logs. Attach a listener to this source to enable all three. A meter listener on its own does not enable dispatch instrumentation. The generator supplies constant route names. Listeners, exporters, sampling, logging implementations and transport may allocate. Measure these separately from the disabled path.

## Deployment evidence

Build and run the package consumer on each target system. [Test-V2Native.ps1](../../scripts/Test-V2Native.ps1) selects the host RID and checks a real loopback API, outbox, generic middleware on a value request, union results, telemetry and a repeated build. The script needs PowerShell 7, the .NET 11 SDK and a native toolchain. On macOS install the Xcode command line tools and run it from a native terminal matching the architecture.

```powershell
pwsh -NoProfile -File ./scripts/Test-V2Native.ps1 -PackagesDir ./artifacts/packages -PackageVersion 2.0.0
```

Use a local feed containing the matching archives. A passing build for one operating system cannot verify another.
