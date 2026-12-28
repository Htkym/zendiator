# Stream ownership

Run `& $skill -Mode Drive @inputs @run -Cases stream -NativeAot`. Omit the switch to limit this to managed consumers.

- [StreamBefore](../fixtures/StreamBefore.cs) holds the first move during validation and rejects overlap. Leaving after the first item must close the source before releasing state. A failed validation must stop acquisition. A pre-cancelled enumeration must avoid it entirely.
- [Struct upstream](../../../../scripts/struct-upstream-package-smoke-test.ps1) exercises typed and boxed enumeration, the typed sink and scoped dependencies. Require STRUCT_UPSTREAM_PACKAGE_OK, SCOPED_DEPENDENCY_PACKAGE_OK and CARRIER_DEPENDENCY_PACKAGE_OK.
- [Pooled producer](../../../../scripts/pooled-producer-package-smoke-test.ps1) exercises full and early enumeration, producer failure and cancellation. Keep the generated source evidence.

The [stream property](../../../../tests/Zendiator.Stream.Tests/StreamPropertyTests.cs) uses CsCheck to compare 10,000 generated prefixes and re-enumerations with the ordered LINQ result. Its scope is the item transform in [Stream.cs](../../../../src/Zendiator.SourceGenerator/Stream.cs) and one release per enumeration. Run Zendiator.Stream.Tests through the .NET test runner.

[Generated cursor tests](../../../../tests/Zendiator.Stream.Tests/GeneratedStreamTests.cs) check while loops, early exit, resource ownership and ambient context. [Iterator diagnostics](../../../../tests/Zendiator.Generator.Tests/StreamIteratorTests.cs) verify ZEN2020 and the optional fallback.

Await each operation once. Keep the scope alive through disposal. See [streaming](../../../../docs/streaming.md) for conversion boundaries and [the bounded model](../../verify-zendiator-formal/SKILL.md) for cleanup precedence.
