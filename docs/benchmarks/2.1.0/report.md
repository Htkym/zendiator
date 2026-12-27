# Zendiator 2.1.0 performance measurements on .NET 11

[日本語](report.ja.md) · [.NET 10 results](report-net10.md) · [Per-pair timings, allocations and build hashes](measurements.json) · [Workload source](../../../benchmarks/Zendiator.V21Benchmarks/Program.cs)

In eight pairs on Windows with both versions at `High` priority, Zendiator 2.1.0 met **14 of 14 time limits and 12 of 12 allocation limits**.

Other runs of this commit met these time limits by priority (`AboveNormal` 11/14). The table of repeated measurements also keeps earlier revisions that exceeded some limits. System load varied between runs.

Enumerating 1,024 items with `await foreach` took 72.3% less time with a synchronous producer and 45.2% less time with `Task.Yield()` per item. The empty-topic measurement calls `IPublisher<int>.PublishAsync` and consumes the returned `PublishOperation`.

## Measurements and targets

Each cell shows the median time and managed bytes per operation over eight runs. Time changes use the measured 2.0.0 baseline. The results use unrounded medians. Pub/Sub is new in 2.1. The FreeList prototype was unavailable, so those rows have no measured baseline.

| Workload | 2.0.0 | 2.1.0 | Time change | Target ceiling | Result |
| --- | ---: | ---: | ---: | ---: | --- |
| Three hooks, synchronous completion | 14.95 ns / 0 B | 4.09 ns / 0 B | -72.6% | 7.18 ns / 0 B | Met |
| New scope, three scoped hooks, first send, disposal | 445.97 ns / 832.12 B | 132.74 ns / 496 B | -70.2% | 171.27 ns / 496 B | Met |
| Stream, five maps, synchronous producer | 19,616.97 ns / 0 B | 5,436.47 ns / 0 B | -72.3% | 5,893.00 ns | Met |
| Stream, five maps, producer yields | 400.83 µs / 27.69 B | 219.78 µs / 2.50 B | -45.2% | 259.20 µs | Met |
| Inline struct request union | 3.08 ns / 24.00 B | 1.17 ns / 0 B | -62.0% | 1.66 ns / 0 B | Met |
| Object dispatch across 64 request types | 62.42 ns / 0 B | 4.32 ns / 0 B | -93.1% | 7.14 ns / 0 B | Met |
| Read-only JSON metadata lookup | 38.66 ns / 0 B | 0.5802 ns / 0 B | -98.5% | 1.87 ns / 0 B | Met |
| Incremental edit to 20 unrelated types | 156.61 µs / 73,228.38 B | 159.70 µs / 35,442.19 B | +2.0% | 300.00 µs / 36,600 B | Met |
| No subscribers | — | 0.4228 ns / 0 B | — | 0.4800 ns / 0 B | Met |
| 16 async subscribers, synchronous completion | — | 23.53 ns / 0 B | — | 27.78 ns / 0 B | Met |
| 16 left after removing 48 of 64 | — | 24.33 ns / 0 B | — | 40.68 ns / 0 B | Met |
| Subscribe, publish, dispose | — | 39.50 ns / 0 B | — | 46.82 ns / 0 B | Met |
| Four subscribers, string key | — | 10.23 ns / 0 B | — | 17.97 ns / 0 B | Met |
| Four subscribers, integer key | — | 9.77 ns / 0 B | — | 26.43 ns / 0 B | Met |

The `SendObjectAsync` workload cycles evenly through 64 request types and checks each reply. It took 93.1% less time than in 2.0.0. With 17 or more request types, the first dynamic dispatch builds a 256-slot index from a `FrozenDictionary`. A type mismatch in the index falls back to an exact dictionary lookup.

## Constructing and sending a union

The main table measures dispatch with a prebuilt, handwritten union. A separate run constructed a new value on each operation and alternated two struct cases before calling `Send`. The type generated from registered routes with `GenerateRequestUnion` took **1.222 ns / 0 B**. The type declared with `[InlineUnion<TFirst, TSecond>]` took **1.224 ns / 0 B**.

Each form completed 16 million operations per process with checksum −16,000,000. Eight fresh processes ran the candidate DLL from the main comparison, each excluding eight warmups per case. Times are medians. Both forms allocated zero bytes in every measured process. Accessing the compatibility property `object? Value` boxes a value-type case.

[Per-process results](generated-unions.json) · [Workload source](../../../benchmarks/Zendiator.V21Benchmarks/GeneratedUnionChecks.cs)

## Stream consumption and scope costs

One stream operation produces 1,024 items, applies five maps to each item and checks the count and sum. The table above measures `await foreach`. The sink rows below use `ConsumeAsync`, which owns the cursor for the entire call. When the next item completes synchronously and the producer can safely run in the caller’s execution context, the sink path can skip per-item coordination.

| Workload | 2.0.0 | 2.1.0 | Time change |
| --- | ---: | ---: | ---: |
| Sink, five maps, synchronous producer | 26,833.41 ns / 0 B | 4,232.68 ns / 0 B | -84.2% |
| Sink, five maps, producer yields | 440.74 µs / 85.06 B | 196.83 µs / 2.19 B | -55.3% |
| Sync publisher, no subscribers | — | 0.4637 ns / 0 B | — |
| Sync subscribe, publish, dispose | — | 44.04 ns / 0 B | — |
| Empty scope | 33.62 ns / 128 B | 32.77 ns / 128 B | -2.5% |
| Resolve stateless mediator and send | 56.03 ns / 128 B | 55.81 ns / 128 B | -0.4% |
| Resolve scoped handler and call directly | 92.41 ns / 336.01 B | 93.41 ns / 336.01 B | +1.1% |
| Resolve scoped mediator and send | 172.85 ns / 392.02 B | 177.52 ns / 384.01 B | +2.7% |

In a 151-route composition, creating a scope, resolving a stateless mediator and sending a request cost 128 B. Resolving a scoped mediator and sending a request added approximately 48 B over resolving and calling the scoped handler directly. The data file also includes separate distributions of 100,000 allocations per path and pair.

## Comparison with other libraries

[All six libraries by workload](../../../benchmarks/README.md#results-by-workload) · [Measurements](comparison.json) · [Earlier candidates](earlier-comparisons.json)

Each library and workload ran in six fresh processes. We ranked unrounded means within the same run. Each runtime covered 83 combinations across 498 processes. Minimum allocations include ties.

| Commit | Runtime | Lowest mean time | Smallest allocation | Of which tied |
| --- | --- | ---: | ---: | ---: |
| `a2d896c` | .NET 11.0.1 | 14/14 | 14/14 | 7 |
| `a2d896c` | .NET 10.0.16 | 14/14 | 14/14 | 7 |
| `86c55e8` | .NET 11.0.1 | 14/14 | 14/14 | 7 |
| `86c55e8` | .NET 10.0.16 | 13/14 | 14/14 | 7 |

Sessions ran at different times and background load varied. Differences across sessions cannot be attributed to code changes alone.

## Results across revisions and runs

Each row summarizes a separate set of eight pairs. Both versions used the same process priority within each set. CPU use was sampled system-wide at the start and end. Other benchmarks shared the same cores during some runs. The checked-in runner uses `Normal` priority. For `AboveNormal` and `High` runs, we set that priority on both benchmark processes before timing. Background load varied during measurement, so differences between rows cannot be attributed to priority alone.

[All runs in this table](repeats.json) include build hashes and pairs of elapsed timer ticks and allocated bytes for both versions. Run order, timer frequency, iteration counts and checksums match the [main data file](measurements.json).

| Start (JST) | Commit | Priority | CPU use | Time limits met | Allocation limits met | Sync enumeration | Empty topic | 16 listeners | Subscribe, publish, dispose |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 12-27 19:54 | `d21d6d4` | Normal | 25% → 31% | 12/14 | 12/12 | 6,735.58 ns | 0.4220 ns | 27.88 ns | 45.90 ns |
| 12-27 20:02 | `d21d6d4` | AboveNormal | 58% → 24% | 14/14 | 12/12 | 5,605.24 ns | 0.3901 ns | 23.44 ns | 41.99 ns |
| 12-27 20:06 | `d21d6d4` | Normal | 76% → 66% | 13/14 | 12/12 | 6,124.19 ns | 0.4305 ns | 26.18 ns | 43.70 ns |
| 12-27 20:17 | `d21d6d4` | Normal | 11% → 32% | 13/14 | 12/12 | 7,717.53 ns | 0.4263 ns | 25.45 ns | 43.63 ns |
| 12-27 21:27 | `86c55e8` | AboveNormal | 69% → 41% | 13/14 | 12/12 | 6,229.11 ns | 0.4231 ns | 25.40 ns | 44.56 ns |
| 12-27 23:12 | `40bedeb` | AboveNormal | 100% → 41% | 10/14 | 12/12 | 6,903.55 ns | 0.4749 ns | 29.29 ns | 52.94 ns |
| 12-27 23:46 | `54005cb` | AboveNormal | 100% → 84% | 12/14 | 12/12 | 6,409.24 ns | 0.4774 ns | 25.05 ns | 47.39 ns |
| 12-28 00:13 | `6f0a2af` | AboveNormal | 98% → 100% | 13/14 | 12/12 | 6,988.85 ns | 0.4323 ns | 24.20 ns | 41.46 ns |
| 12-28 00:44 | `a2d896c` | AboveNormal | 45% → 49% | 11/14 | 12/12 | 6,796.21 ns | 0.5348 ns | 23.60 ns | 63.56 ns |
| 12-28 00:53 | `a2d896c` | High | 100% → 49% | 14/14 | 12/12 | 5,436.47 ns | 0.4228 ns | 23.53 ns | 39.50 ns |

## Method

- The main table reports the run that started at 2026-12-28 00:53 JST with `High` process priority for both versions.
- The ceilings are absolute. Relative changes use the local 2.0.0 measurements. The original prototype was unavailable, so some baselines, including incremental edits, differ from the proposal.
- For `AboveNormal` and `High` we replaced the [runner’s](../../../benchmarks/Zendiator.V21Benchmarks/Run.ps1) benchmark invocations of `dotnet` with `Start-Process -PassThru` and immediately set `$process.PriorityClass` to the priority shown in the table. For the `High` rerun we verified that all build outputs matched the original run byte for byte and used the same benchmark order.
- Windows 11 x64 build 26300, Intel Core Ultra 7 258V, .NET SDK 11.0.100, .NET 11.0.0, Release, CPU mask `0xF`.
- The fixture used 2.0.0 commit `948a7ff424ca42711ab61602c1f4096275544604` and 2.1.0 commit `a2d896c20c1e2538ce0c8bbd7c34f87ec0ef3d00`. Both builds used the same benchmark source.
- Each pair ran in separate processes, alternating AB and BA for eight pairs. Each case had eight excluded warmups with the same iteration count as the measured run and a minimum of 512 iterations.
- Both versions matched on iteration counts and checksums for 14 shared cases. Eight additional Pub/Sub cases checked delivery counts on 2.1.0. Allocation counters cover the entire process for streams that yield and the current thread for other cases.
- The JSON workload reads metadata captured at registration. It excludes HTTP transport and serialization. The incremental edit replaces a parsed syntax tree and reruns the generator. The 36.6 KB allocation ceiling uses 36,600 B.

[Reproduction instructions](../../../benchmarks/README.md) · [2.1.0 cross-library results](../../../benchmarks/README.md#results-by-workload)
