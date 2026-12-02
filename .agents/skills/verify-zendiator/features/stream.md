# Stream routes and resource ownership

A Stream route exposes an async enumerable or passes items to a caller-owned sink. Consumers can add ordered callbacks, filters, maps, typed middleware or operation-owned sessions.

## Sub-features

- `stream-input` covers an iterator, explicit cursor sources and typed and legacy middleware.
- `stream-before` observes first-move validation, asynchronous suspension and rejection before the source opens.
- `stream-ownership` exercises early exit, cancellation, a rejected concurrent move and reverse-order release.
- `stream-sink` passes items through a struct upstream to a sink with awaited consumption.
- `stream-pool` opts a real cursor into the generator and checks items, fault identity and cleanup.

## How to get to it (user POV)

Use [Stream contracts](../../../../src/Zendiator.Abstractions/Streams), [StreamBefore and StreamPipeline](../../../../src/Zendiator/Configuration/ZendiatorConfiguration.cs), and [owned and borrowed factories](../../../../src/Zendiator.Abstractions/Configuration/ISessionFactory.cs). Call `StreamAsync` or `StreamSource(...).ConsumeAsync(...)` from a scope using the [stream guide](../../../../docs/streaming.md). Opt in via [GeneratePooledProducer](../../../../src/Zendiator.Abstractions/Configuration/GeneratePooledProducerAttribute.cs).

## Driving it with PowerShell

Preconditions: the matching local packages. Native mode runs the packaged stream smokes with Windows x64 Native AOT as well.

- Run `& $skill -Mode Drive @inputs @run -Cases stream -NativeAot`. [StreamBefore](../fixtures/StreamBefore.cs) holds the first move until validation can finish, requires a second move to fail, takes one item, and checks source disposal before owned-session disposal. It separately checks a validation exception and a pre-canceled enumeration.
- [Struct upstream package smoke](../../../../scripts/struct-upstream-package-smoke-test.ps1) calls both middleware interfaces and consumes through the typed sink. Require the three `*_PACKAGE_OK` outputs covering stream, eager DI and carrier DI.
- [Pooled producer package smoke](../../../../scripts/pooled-producer-package-smoke-test.ps1) performs complete and early enumeration, a producer exception and cancellation. Keep generated helper evidence under `pooled`. The [dispatch samples](dispatch.md) exercise iterator and filter/map consumption.

## Gotchas

The guarded path and flat iterator path have different acquisition points. Await movement and disposal and preserve the owner's scope. In an HTTP application, the caller owns serialization and the request lifetime. The native smokes execute library consumers directly. See [stream ownership and supported deployment](../../../../docs/release/known-limitations.md#stream-ownership-and-use).
