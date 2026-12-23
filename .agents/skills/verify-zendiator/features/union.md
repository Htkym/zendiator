# C# 15 union forwarding

Run `& $skill -Mode Drive @inputs @run -Cases union -NativeAot` with the .NET 11 SDK. The [driver](../../../../scripts/request-union-package-smoke-test.ps1) builds contracts and consumers separately. It compares implementation and reference assemblies across compatible .NET 10 and .NET 11 targets. Use the runtime-specific switch only on a configured AOT host.

Check the actual [calls](../../../../tests/Zendiator.RequestUnion.Tests/Program.cs), zero steady-state allocation for the measured generated case, original token and exception identity and the empty and unknown union controls. Require the producer hash to remain stable when the support reference changes. Require the invalid declaration matrix and suppressed-diagnostic controls to reject invalid routes. Inspect generated source and diagnostics for any mismatch.

The [adapters case](adapters.md) covers response unions. [Formal verification](../../verify-zendiator-formal/SKILL.md) independently checks the registration and forwarding observations.
