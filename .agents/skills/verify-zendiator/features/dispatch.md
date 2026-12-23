# Typed dispatch and pipelines

Run `& $skill -Mode Drive @inputs @run -Cases dispatch`. Restore each sample from the selected feed and run its Release output.

- [GettingStarted](../../../../samples/Zendiator.Sample.GettingStarted/Program.cs) must return 42, Hello, Ada! and the transformed stream items 20 and 40.
- [GenericLookup](../../../../samples/Zendiator.Sample.GenericLookup/Program.cs) must return Keyboard, Ada and status 3 through closed routes.
- [ComposedApp](../../../../samples/Zendiator.Sample.ComposedApp/Program.cs) retries a failure. Read attempts reach two and stay there on the cache hit. Ordered results must be 15 and 16 for sync, 25 and 26 for async and number=20 and number=40 for the stream.

Use [DI](di.md) for the cross-project host and [unions](union.md) for generated case forwarding.
