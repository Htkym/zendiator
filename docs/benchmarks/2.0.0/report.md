# Zendiator 2.0.0 timing, allocation and code generation results

[Comparison tables](../../../benchmarks/README.md) · [日本語の比較表](../../../benchmarks/README.ja.md) · [Six observations per library and workload](comparison.json) · [Probe observations](probes.csv) · [Allocation checks](allocations.csv)

## Scope

The primary comparison covers 14 workloads and six libraries on two runtimes. Immediate.Handlers has no matching notification workload. Each runtime has 83 library/workload pairs and six observations per pair, for 996 timed processes across both runtimes.

The [measured source](https://github.com/Htkym/zendiator/commit/a5a86f0211db77f995681546ef5f4a0c1cbab2d5) identifies the exact revision for the tables and probes. The [comparison data](comparison.json) records the source and benchmark trees, runtime versions, build hashes and unrounded observations.

The probes used Windows 11 x64, Intel Core Ultra 7 258V, SDK 11.0.101, .NET 11.0.1 and Release optimization. We restricted the process to logical CPUs 0–3, the performance cores of this machine. The peer comparison also covers .NET 10.0.16 with SDK 11.0.100.

The 1.1.0 column combines the [earlier published results](../1.1.0/comparison.json) with the additional measurements that set the design targets. The 2.0.0 numbers are new observations. Runtime versions, scheduling, implementations and measurement methods differ across releases. Compare libraries within the same run.

## Performance and allocation targets

| Operation | 1.1.0 reference | Target | 2.0.0 observation |
| --- | ---: | ---: | ---: |
| SendAsync, 0 stages | 1.35 ns | ≤ 1.35 ns and 0 B | 0.88 ns, 0 B |
| SendAsync, 5 synchronous stages | 5.58 ns | ≤ 5.00 ns and 0 B | 3.30 ns, 0 B |
| Five wrappers, handler suspends | 21,573 ns | ≤ 2,200 ns and 0 B from the pipeline | 301.58 ns, 0 B in the controlled run |
| Five hook pairs, handler suspends | 2,348 ns | ≤ 1,800 ns and 0 B from the pipeline | 392.54 ns, 0 B in the controlled run |
| Stream, full and early exit with two tokens | 168–1,578 B | 0 B in steady state | 0 B across 10,000 enumerations of each case |
| Create and dispose a DI scope, dispatch once among 151 stateless routes | 1,752 B | ≤ 128 B | 128 B with or without the send |
| Additional storage for a scoped mediator, one route used | — | ≤ 64 B | 56.00 B above direct handler resolution |
| Generated composition, 151 routes | 333,662 B | ≤ 50,000 B | 44,991 B stateless, 49,183 B explicitly scoped |
| Generator source | 1,212,394 B | Reduce by at least 40% | 187,017 B, down 84.6% |
| Public middleware and continuation interfaces | 46 | ≤ 4 | 4 |
| Validation short-circuit, cached reference case | — | ≤ 5 ns and 0 B | 1.93 ns, 0 B |
| Validation short-circuit, inline value case | — | ≤ 5 ns and 0 B | 2.53 ns, 0 B |
| Disabled telemetry | — | ≤ 0.3 ns additional time and 0 B | 0.109 ns median paired difference, 0 B |
| Closed generic middleware on a value request | Runtime restriction | Native AOT support, 0 B on the typed path | Closed by the generator, 0 B over 10,000 calls |

The first two rows use BenchmarkDotNet means for synchronously completing calls on .NET 11.0.1. On .NET 10.0.16 those operations averaged 1.3486 ns and 4.4094 ns, both at 0 B. The zero-stage estimate is close to its target and varies from process to process.

The other latency values use the [V2 probes](../../../benchmarks/Zendiator.V2Benchmarks/Program.cs). Four warmup rounds precede eight measured rounds. The table shows mean elapsed time per operation except where the paired median is explicitly indicated. Each round checks the result. [Allocation checks](allocations.csv) run separately.

## Library comparison

| Runtime | Lowest mean time | Lowest or tied allocation |
| --- | ---: | ---: |
| .NET 11.0.1 | 14 / 14 | 14 / 14 |
| .NET 10.0.16 | 14 / 14 | 14 / 14 |

We checked the stable versions available from NuGet on 2026-12-23. [Immediate.Handlers](https://www.nuget.org/packages/Immediate.Handlers/4.4.0) moved from 4.3.0 to 4.4.0. [MediatR](https://www.nuget.org/packages/MediatR/15.0.0), [Mediator](https://www.nuget.org/packages/Mediator.SourceGenerator/3.0.2), [DispatchR.Mediator](https://www.nuget.org/packages/DispatchR.Mediator/2.3.1) and [Foundatio.Mediator](https://www.nuget.org/packages/Foundatio.Mediator/1.3.3) already matched the stable versions in the lock files.

The [workloads and reproduction commands](../../../benchmarks/README.md) describe the scope boundaries, per-item suspension and known DispatchR disposal difference. The repository keeps the historical adapter label `MediatRHistorical` for MediatR. Immediate.Handlers has no corresponding notification workload. Library rankings use unrounded per-workload estimates and include allocation ties. They describe this hardware and workload mix.

### Scheduling sensitivity

A separate [unrestricted control](unrestricted.json) on .NET 11.0.0 used an earlier revision, `fc4bcfd`. It measured 0.76 ns for the zero-stage send and 5.53 ns for the five-stage send. Zendiator had the lowest mean time in 13 of 14 rows and the lowest or tied allocation in all 14. The first scoped hook invocation averaged 1,077 ns for Zendiator and 1,047 ns for Immediate.Handlers. Their respective medians were 1,080 and 1,098 ns.

In a diagnostic loop with the same five operations, the median direct call took 3.32 ns on CPUs 0–3 and 5.99 ns on CPUs 4–7. Through the mediator the medians were 4.17 and 8.20 ns. The two core groups have different performance characteristics. This motivated selecting a common group for all libraries and verifying the CPU mask at process setup and exit. The unrestricted control is separate from the comparison tables.

### Cancellation checks

On `94afce6`, the .NET 10.0.16 five-stage send averaged 5.43 ns with no allocation. Its Tier 1 machine code retained a cancellation test between successive Before calls even when the caller passed the default token. In a separate loop that called the same five operations directly, the median was 3.55 ns. That loop is a diagnostic and uses different timing from BenchmarkDotNet.

The generator now checks whether the token can be canceled once on entry to an eligible stateless pipeline. A cancellable token still gets checked at entry and after every successful Before. The [regression tests](../../../tests/Zendiator.V2.Tests/RequestReplacementTests.cs) cover both initial cancellation and cancellation by an earlier stage. The compiled benchmark method shrank from 624 to 461 bytes while retaining all five work calls. A check of that workload alone averaged 4.39 ns over six processes. The tables use the subsequent full runs.

## How to interpret zero allocation

- The [allocation probe](../../../benchmarks/Zendiator.V2Benchmarks/AllocationChecks.cs) warms each operation 1,024 times, then checks the exact change in `GC.GetAllocatedBytesForCurrentThread()` for 10,000 calls. Its synchronization context requires a genuine suspension and resumes the operation on the same thread. Each stream has five transformations, two distinct live tokens and a `Task.Yield()` per item. Full enumeration reads 1,024 items. Early exit reads the first of 16. The checksum depends on all five stages. The parallel notification check uses synchronously completing subscribers.
- The separate BenchmarkDotNet comparison included worker-thread activity. On .NET 11.0.1, the full-stream averages were 0 B/op for synchronous input and 0 B/op for asynchronous input. Early exit averaged 0 B/op and 0.000526 B/op, respectively. On .NET 10.0.16, the full-stream averages were 0 B/op for synchronous input and 7.014749 B/op for asynchronous input. Early exit averaged 0 B/op and 0.000843 B/op, respectively. The controlled check isolates the steady-state path and also checks both live cancellation tokens.
- In the .NET 10 asynchronous full stream, five of six runs recorded zero allocation. One process measured 9,512 bytes in its 226-operation allocation iteration (42.09 B/op). The comparison includes this observation. The original run records byte counts, which do not identify the allocated types. It did not recur in the [separate replays](diagnostics.json).
- The time probe runs on the thread pool with 50,000 sends per round. It records `GC.GetTotalAllocatedBytes(true)` for suspending calls. The wrapper run reported 0 B. The hook run reported 11,880 B over 400,000 calls, or 0.0297 B/op process-wide. Thread migration, pool misses and application code can all affect that counter.
- A separate diagnostic observed the heap before and after three million hook calls in a no-GC region with ClrMD 4.1.745802. It found 368 additional 104-byte state-machine boxes for the benchmark handler `Suspend.HandleAsync` and no additional boxes for the generated pipeline. The same check found no new generated cursor or state-machine objects over three million early exits or 5,000 full streams. This is a type-level observation under the stated conditions. It does not guarantee zero process allocations under arbitrary load.
- The compiler's standard C# 15 `union` stores a value case in object storage. Constructing the benchmark's value error with this representation took 3.91 ns and 24 B/op. The allocation-free value case uses an explicit `[Union]` struct with inline storage and typed `TryGetValue`. Reading its object-valued `Value` may box. See [the measured types](../../../benchmarks/Zendiator.V2Benchmarks/Scenarios.cs) and [C# non-boxing union access](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/union#non-boxing-access-pattern).

### Stream allocation replays

We matched the runtime, contracts, use-case and BenchmarkDotNet DLLs to their recorded SHA-256 values on both runtimes. Using the same typed five-stage stream with separate request and enumerator tokens, each runtime reported 0 B over 10,000 full enumerations and 10,000 early exits on a single thread. On the thread pool, 100 batches of 226 asynchronous full enumerations also measured 0 B on each runtime. We could not identify the source of the isolated 9,512 bytes.

For early exit, a second diagnostic inspected the heap before and after 3,932,160 operations per runtime inside a no-GC region. On .NET 10 it recorded 5,248 B and 164 new 32-byte work items. On .NET 11 it recorded 1,248 B and 39 such items. Every new work item held the callback object from [BenchmarkDotNet's ValueTask waiter](https://github.com/dotnet/BenchmarkDotNet/blob/v0.15.8/src/BenchmarkDotNet/Helpers/AwaitHelper.cs#L10-L40). The callback signals a ManualResetEventSlim. These counts account for all measured allocations in the replays. We kept the original timing-run allocations in the comparison.

## Telemetry

We measured the same validation failure with and without `UseOpenTelemetry()`, with no activity listener attached. Each of the eight rounds uses 32 pairs of 500,000 direct calls. We alternate the execution order within each pair of batches. Each batch has its own typed loop to keep delegate specialization out of the measured operations. The 256 differences have a median of 0.1085 ns and an interquartile range of 0.08225–0.13715 ns. The arithmetic mean difference was 0.13035 ns. All observations are in [the CSV](probes.csv).

## Scale, code generation and compatibility

The [scale fixture](../../../benchmarks/Zendiator.V2Benchmarks/Zendiator.V2Benchmarks.csproj) sends to the last of 151 handlers. Direct scoped handler resolution took about 336 B including the scope, compared with about 392 B through the explicitly scoped mediator. The stateless mediator is shared across scopes. The composition sizes count the emitted UTF-8 files on disk. The separate object dispatch switches add 14,315 B and 14,316 B respectively. The [generator tests](../../../tests/Zendiator.Generator.Tests/GeneratorTests.cs) enforce the composition budget and check that fusion and emission remain cached when an unrelated file changes. Adding a route and changing a callback must invalidate the appropriate outputs.

For generic middleware the generator registers each matching closed type once and leaves existing factories in place. The [Native AOT matrix](../../../scripts/aot-matrix-test.ps1) resolves that closed type through DI and checks its identity against the actual middleware called for a value-type request. The [notification consumer](../../../tests/Zendiator.RequestUnion.Tests/Program.cs) also sends a value-type event through the explicit generic synchronous method.

The source comparison counts tracked C# files below `src/Zendiator.SourceGenerator` at 1.1.0 and at the measured commit, excluding build products and normalizing line endings to LF. The four contracts are `IMiddleware`, `ISyncMiddleware`, `IContinuation` and `ISyncContinuation`.

## Native AOT application checks

The [host-native verification script](../../../scripts/Test-V2Native.ps1) runs the package-based [order API](../../aspnetcore.md). It checks outbox replay, HTTP responses, telemetry and repeated generation. Its final 1,000-request loop includes HTTP transport and client work. Keep that measurement separate from the dispatch timings. See [platform requirements and commands](../../release/known-limitations.md#native-aot).
