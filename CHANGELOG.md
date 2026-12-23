# Changelog

## 2.0.0

- Default and named registrations now generate the same typed API. Both support assembly scanning, synchronous and asynchronous requests, streams and notifications.
- Replace the v1 hook, wrapper and session contracts with lifecycle methods on `[Middleware]` types or the typed continuation interfaces. Migration actions are available in Zendiator.CodeFixes.
- Response unions support validation without exceptions. C# 15 input unions cover synchronous and asynchronous requests, streams and notifications.
- The generator closes generic middleware for value types, shares eligible stateless services and produces pooled cursors for supported stream iterators.
- Add generated POST endpoints with Zendiator.AspNetCore and test a handler with Zendiator.Testing. The runtime also supports bounded object dispatch, outbox JSON metadata, tracing, metrics, logging and execution plans.

[Breaking changes and migration](docs/upgrading.md) · [Release notes](docs/release/2.0.0-release-notes.md) · [Measurements](docs/benchmarks/2.0.0/report.md)

## 1.1.0

- Named compositions can register a C# 15 request union on .NET 11 and dispatch each case through its existing typed asynchronous route.
- .NET 10 and C# 14 remain supported for ordinary requests, notifications and streams.

[Release notes](docs/release/1.1.0-release-notes.md) · [Upgrade guide](docs/upgrading.md)

## 1.0.1

- Stream cursors use less memory for cancellation. With the existing `[GeneratePooledProducer]` option enabled on the input cursor, reading 1,024 asynchronous items through five middleware stages allocated 1,586 B per operation.
- `ClosedServiceCacheMode.Auto` is the default for named compositions. In the five-stage Send benchmark, creating a scope, sending once and disposing the scope now allocates 560 B, down from 624 B in 1.0.0.
- The optional `Zendiator.CodeFixes` package now includes the Zendiator NuGet icon.

[Release notes](docs/release/1.0.1-release-notes.md) · [Benchmark results](benchmarks/README.md)

## 1.0.0

- Conditional DI registration honors a null receiver. Assigning the registration method itself to a delegate now reports ZEN0020 during the build.
- Stream middleware can forward or decorate a cursor. The mediator selects the forwarding path using the cursor actually returned and its cancellation token.
- PackageReference builds report a version mismatch between Zendiator and Zendiator.Abstractions.

See the [release notes](docs/release/1.0.0-release-notes.md) and the [upgrade guide](docs/upgrading.md).

## 0.7.0

Eligible closed `SendAsync` routes with synchronous Before hooks resolve their receivers before running the first hook. Review handler construction timing and Transient sharing when upgrading applications that depend on either behavior.

## 0.6.0

The handler marker changed from `[ZendiatorHandler]` to `[Handler]`. Standard Stream middleware gained the typed `OpenAsync<TNext>` overload and retained an adapter for the existing overload.

## 0.5.0–0.5.1

Named compositions added explicit handler selection and ordered pipelines. Stream handlers can supply either an async enumerable or a named cursor. The optional CodeFixes package can add a missing `[Handler]` attribute. Version 0.5.1 added the experimental `[GeneratePooledProducer]` attribute.

## 0.1–0.4

The initial releases introduced typed dispatch, notification subscribers, multiple-handler results, synchronous requests and Streams. From 0.3.0 the default Scoped mediator reuses its Transient dependencies and the DI container owns disposal. Version 0.4.0 added synchronous Stream input validation and a span-based overload for synchronous multiple-handler results.
