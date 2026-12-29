# Zendiator changelog

## 2.2.0

[Release notes](docs/release/2.2.0-release-notes.md) · [日本語](docs/release/2.2.0-release-notes.ja.md) · [Upgrade guide](docs/upgrading.md)

- Follow links from generated mediator overloads to middleware, handlers and cascaded messages.
- Opt in to Markdown execution plans with HTTP responses, SSE and follow-up deliveries. Multi-target projects keep separate reports.
- Declare two to eight inline union cases. Apply group conventions and request or handler metadata to Minimal APIs.
- Trace DI lifetime diagnostics to handlers and registrations, including `TryAdd`. Apply Roslyn fixes for missing handlers, union cases and subscription ownership.

## 2.1.0

[Release notes](docs/release/2.1.0-release-notes.md) · [日本語](docs/release/2.1.0-release-notes.ja.md) · [Upgrade guide](docs/upgrading.md) · [Pub/Sub](docs/pubsub.md) · [Performance](benchmarks/README.md)

- Ship separate `net10.0` and `net11.0` assemblies in Zendiator, Abstractions, PubSub, AspNetCore and Testing.
- Compose local registration modules, combine route predicates and inject services into middleware callbacks.
- Split synchronously completed hooks, share scoped activation and fuse synchronous stream transforms. Require pooling with ZEN2020.
- Generate request unions from registrations or a two-case partial declaration and dispatch through typed accessors. Use frozen lookup above 16 object routes.
- Add the optional Zendiator.PubSub package, keyed topics, streams, replay, scope cleanup, telemetry and ZEN2030.
- Bind HTTP requests, describe union responses in OpenAPI and stream SSE with JSON metadata resolved at startup.
- Deliver cascaded messages, audit scoped dependencies, migrate MediatR with ZEN2003 and spy on nested production calls.

## 2.0.0

[Release notes](docs/release/2.0.0-release-notes.md) · [Upgrade from 1.x](docs/upgrading.md) · [日本語の更新ガイド](docs/upgrading.ja.md) · [Performance comparison](benchmarks/README.md)

### Breaking changes

- Default and named compositions share one [registration API](docs/dispatch.md). The generator infers dispatch methods from handler contracts.
- [Middleware callbacks and typed continuations](docs/pipelines.md) replace the 1.x hooks, wrappers and sessions. Recompile all consumers. [Roslyn code actions](src/Zendiator.CodeFixes/README.md) migrate supported declarations.
- Eligible stateless receivers can share instances. Scoped services resolve on demand and transient services resolve per invocation.
- Concrete [stream routes](docs/streaming.md) return typed streams. Each enumeration rents an independent cursor and honors both cancellation tokens.

### New capabilities

- [C# 15 unions](docs/unions.md) cover request, response, stream and notification cases. Validation middleware can return an error before dispatch.
- Synchronous publication, base and interface subscribers, and three [publish strategies](docs/pipelines.md#publish-an-event) support ordered and concurrent processing.
- [Zendiator.AspNetCore](src/Zendiator.AspNetCore/README.md) generates POST endpoints. [Zendiator.Testing](src/Zendiator.Testing/README.md) runs handlers with selected subrequest replacements.
- The runtime supports [object dispatch, outbox JSON metadata and telemetry](docs/aspnetcore.md). The generator can write [execution plans](docs/diagnostics/configuration.md#execution-plan).
- The generator closes generic middleware for value types and converts supported iterators into reusable cursors. The [measurement report](docs/benchmarks/2.0.0/report.md) covers allocations and dispatch latency.

## 1.1.0

- Named compositions can register a C# 15 request union on .NET 11 and dispatch each case through its existing typed asynchronous route.
- .NET 10 and C# 14 remain supported for ordinary requests, notifications and streams.

[Archived release notes](docs/release/1.1.0-release-notes.md) · [1.1.0 measurements](docs/benchmarks/1.1.0/comparison.json)

## 1.0.1

- Stream cursors use less memory for cancellation. With the existing `[GeneratePooledProducer]` option enabled on the input cursor, reading 1,024 asynchronous items through five middleware stages allocated 1,586 B per operation.
- `ClosedServiceCacheMode.Auto` is the default for named compositions. In the five-stage Send benchmark, creating a scope, sending once and disposing the scope now allocates 560 B, down from 624 B in 1.0.0.
- The optional `Zendiator.CodeFixes` package now includes the Zendiator NuGet icon.

[Archived release notes](docs/release/1.0.1-release-notes.md) · [1.0.1 measurements](benchmarks/results/f2973af-representative-summary.csv)

## 1.0.0

- Conditional DI registration honors a null receiver. Assigning the registration method itself to a delegate now reports ZEN0020 during the build.
- Stream middleware can forward or decorate a cursor. The mediator selects the forwarding path using the cursor actually returned and its cancellation token.
- PackageReference builds report a version mismatch between Zendiator and Zendiator.Abstractions.

See the [archived release notes](docs/release/1.0.0-release-notes.md).

## 0.7.0

Eligible closed `SendAsync` routes with synchronous Before hooks resolve their receivers before running the first hook. Review handler construction timing and Transient sharing when upgrading applications that depend on either behavior.

## 0.6.0

The handler marker changed from `[ZendiatorHandler]` to `[Handler]`. Standard Stream middleware gained the typed `OpenAsync<TNext>` overload and retained an adapter for the existing overload.

## 0.5.0–0.5.1

Named compositions added explicit handler selection and ordered pipelines. Stream handlers can supply either an async enumerable or a named cursor. The optional CodeFixes package can add a missing `[Handler]` attribute. Version 0.5.1 added the experimental `[GeneratePooledProducer]` attribute.

## 0.1–0.4

The initial releases introduced typed dispatch, notification subscribers, multiple-handler results, synchronous requests and Streams. From 0.3.0 the default Scoped mediator reuses its Transient dependencies and the DI container owns disposal. Version 0.4.0 added synchronous Stream input validation and a span-based overload for synchronous multiple-handler results.
