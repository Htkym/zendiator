# C# 15 union forwarding

Run `& $skill -Mode Drive @inputs @run -Cases union -NativeAot` with the .NET 11 SDK. The [driver](../../../../scripts/request-union-package-smoke-test.ps1) builds contracts and consumers separately. It compares implementation and reference assemblies across compatible .NET 10 and .NET 11 targets. Use the runtime-specific switch only on a configured AOT host.

Check the actual [calls](../../../../tests/Zendiator.RequestUnion.Tests/Program.cs), zero steady-state allocation for the generated case and the inline .NET 11 sync and async value cases (`InlineNumbers 0 B/op`), original token and exception identity and the empty and unknown union controls. Require the producer hash to remain stable when the support reference changes. Require the invalid declaration matrix and suppressed-diagnostic controls to reject invalid routes. Inspect generated source and diagnostics for any mismatch.

[Inline cases](../../../../tests/Zendiator.V2.Tests/StreamUnionTests.cs) must reject the empty value and dispatch 20,000 value cases without boxing. Check the 16/17 object route threshold with [generator tests](../../../../tests/Zendiator.Generator.Tests/RequestUnionTests.cs).

The [adapters case](adapters.md) covers response unions. [Formal verification](../../verify-zendiator-formal/SKILL.md) independently checks the registration and forwarding observations.

Run the [generated union tests](../../../../tests/Zendiator.V2.Tests/GeneratedUnionTests.cs) and the [registration example](../../../../docs/unions.md) against the candidate. Check that `GenerateRequestUnion` uses the final selection after scans and modules, and that `[InlineUnion<TFirst, TSecond>]` generates its own contract even without a local registration. Import both types from a separate consumer using reference and implementation assemblies. Exercise changing value cases through `Send`, including construction in the allocation counter, and check the output with Native AOT. Keep these measurements separate from dispatch on prebuilt inputs.
