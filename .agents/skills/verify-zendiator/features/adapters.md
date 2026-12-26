# Testing and HTTP adapters

Run `& $skill -Mode Drive @inputs @run -Cases adapters -NativeAot` on the staged feed. Omit the switch for the managed check.

- [Testing](../fixtures/Testing.cs) creates a handler without building a provider. The spy replaces one nested tax query. The outer middleware multiplies the response to 42. Verify both observed request values and the plan emitted under obj by the named composition.
- [Sample.Api](../../../../samples/Zendiator.Sample.Api/Program.cs) starts a loopback server. The command replay and the three HTTP cases must reach 201, 400 with problem details and 403. The 1,000-request loop checks the handler count, 1,004 activities and 1,004 histogram measurements.
- Check the DLLs from both application output directories against the package hashes. The native pass repeats the HTTP check with reflection-based JSON disabled, validates the execution plan and rebuilds with emitted sources in the project tree.

[HTTP tests](../../../../tests/Zendiator.V2.Tests/HttpTests.cs) compare generated metadata and runtime status codes. They exercise GET, DELETE, PUT, POST, PATCH, short-circuit validation and live keyed SSE cancellation. [Spy tests](../../../../tests/Zendiator.V2.Tests/TestingTests.cs) cover named and default proxies, sync dispatch, notifications and stream replacements. The [Pub/Sub consumer](../../../../tests/Zendiator.V2.Tests/HttpTests.cs) drives the cross-assembly fallback.

The elapsed time includes the client and loopback transport. Use the dispatch benchmarks for per-call timings.
