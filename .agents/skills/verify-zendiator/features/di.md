# Registration, lifetime and notification

Run `& $skill -Mode Drive @inputs @run -Cases di`.

- [DI package smoke](../../../../scripts/di-package-smoke-test.ps1) uses an external contracts project and an application package reference. Require all three values 42, 101 and 202 from the valid host. The packages case checks invalid registrations and calls.
- The [sample host](../../../../samples/Zendiator.Sample.Host/Program.cs) retains the application and contracts project boundaries and replaces product references with package references. Check creation, validation, cache invalidation, audit and publication of the same purge ID, parsing, reset, ping and streaming.
- [Stream](stream.md) covers dependency lifetime at enumeration. The cache and v2 test projects independently cover custom factories, competing first resolutions, scoped ownership, explicit transients and exact notification order.

[Nested modules](../../../../tests/Zendiator.DiConfiguration.Tests/DiRuntimeTests.cs) test predicates and injected callback services. [Pipeline audits](../../../../tests/Zendiator.Generator.Tests/PipelineAuditTests.cs) check shared scoped dependencies, captive services and registration cycles.

Dispose the scope after awaiting every operation. Retain the command logs if any ID differs or a handler runs twice.
