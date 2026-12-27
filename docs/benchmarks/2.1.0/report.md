# Zendiator 2.1.0 performance measurements

[日本語](report.ja.md) · [Per-pair timings, allocations and build hashes](measurements.json) · [Workload source](../../../benchmarks/Zendiator.V21Benchmarks/Program.cs)

In eight pairs on Windows with both versions at `AboveNormal` priority, Zendiator 2.1.0 met **all 14 time limits and all 12 allocation limits**.

At `Normal` priority the same commit met 12, 13 and 13 of the 14 time limits across three runs. Synchronous enumeration exceeded its time limit in all three. All 12 allocation limits held in every run.

Compared with 2.0.0, enumerating 1,024 items with `await foreach` took 69.6% less time with a synchronous producer and 50.1% less time with `Task.Yield()` per item. The empty-topic measurement calls `IPublisher<int>.PublishAsync` and consumes the returned `ValueTask`.

## Measurements and targets

Each cell shows the median time and managed bytes per operation over eight runs. Time changes use the measured 2.0.0 baseline. The results use unrounded medians. Pub/Sub is new in 2.1. The FreeList prototype was unavailable, so those rows have no measured baseline.

| Workload | 2.0.0 | 2.1.0 | Time change | Target ceiling | Result |
| --- | ---: | ---: | ---: | ---: | --- |
| Three hooks, synchronous completion | 14.80 ns / 0 B | 3.99 ns / 0 B | -73.1% | 7.18 ns / 0 B | Met |
| New scope, three scoped hooks, first send, disposal | 451.63 ns / 832.12 B | 129.83 ns / 496 B | -71.3% | 171.27 ns / 496 B | Met |
| Stream, five maps, synchronous producer | 18,418.29 ns / 0 B | 5,605.24 ns / 0 B | -69.6% | 5,893.00 ns | Met |
| Stream, five maps, producer yields | 460.01 µs / 27 B | 229.50 µs / 2.50 B | -50.1% | 259.20 µs | Met |
| Inline struct request union | 3.14 ns / 24.00 B | 1.10 ns / 0 B | -65.1% | 1.66 ns / 0 B | Met |
| Object dispatch across 64 request types | 62.54 ns / 0 B | 4.74 ns / 0 B | -92.4% | 7.14 ns / 0 B | Met |
| Read-only JSON metadata lookup | 37.30 ns / 0 B | 0.5706 ns / 0 B | -98.5% | 1.87 ns / 0 B | Met |
| Incremental edit to 20 unrelated types | 158.99 µs / 73,305.28 B | 141.30 µs / 35,410.19 B | -11.1% | 300.00 µs / 36,600 B | Met |
| No subscribers | — | 0.3901 ns / 0 B | — | 0.4800 ns / 0 B | Met |
| 16 async subscribers, synchronous completion | — | 23.44 ns / 0 B | — | 27.78 ns / 0 B | Met |
| 16 left after removing 48 of 64 | — | 23.26 ns / 0 B | — | 40.68 ns / 0 B | Met |
| Subscribe, publish, dispose | — | 41.99 ns / 0 B | — | 46.82 ns / 0 B | Met |
| Four subscribers, string key | — | 13.61 ns / 0 B | — | 17.97 ns / 0 B | Met |
| Four subscribers, integer key | — | 12.75 ns / 0 B | — | 26.43 ns / 0 B | Met |

The `SendObjectAsync` workload cycles evenly through 64 request types and checks each reply. It took 92.4% less time than in 2.0.0. With 17 or more request types, the first dynamic dispatch builds a 256-slot index from a `FrozenDictionary`. A type mismatch in the index falls back to an exact dictionary lookup.

## Stream consumption and scope costs

One stream operation produces 1,024 items, applies five maps to each item and checks the count and sum. The table above measures `await foreach`. The sink rows below use `ConsumeAsync`, which owns the cursor for the entire call. When the next item completes synchronously and the producer can safely run in the caller’s execution context, the sink path can skip per-item coordination.

| Workload | 2.0.0 | 2.1.0 | Time change |
| --- | ---: | ---: | ---: |
| Sink, five maps, synchronous producer | 26,403.38 ns / 0 B | 3,989.24 ns / 0 B | -84.9% |
| Sink, five maps, producer yields | 471.27 µs / 26.69 B | 210.71 µs / 3.38 B | -55.3% |
| Sync publisher, no subscribers | — | 0.4453 ns / 0 B | — |
| Sync subscribe, publish, dispose | — | 43.58 ns / 0 B | — |
| Empty scope | 32.36 ns / 128 B | 32.41 ns / 128 B | +0.2% |
| Resolve stateless mediator and send | 53.48 ns / 128 B | 56.57 ns / 128 B | +5.8% |
| Resolve scoped handler and call directly | 89.74 ns / 336.01 B | 95.63 ns / 336.01 B | +6.6% |
| Resolve scoped mediator and send | 164.09 ns / 392.02 B | 171.36 ns / 384.01 B | +4.4% |

In a 151-route composition, creating a scope, resolving a stateless mediator and sending a request cost 128 B. Resolving a scoped mediator and sending a request added approximately 48 B over resolving and calling the scoped handler directly. The data file also includes separate distributions of 100,000 allocations per path and pair.

## Variation across runs

Each row summarizes a separate set of eight pairs. Both versions used the same process priority within each set. CPU use was sampled system-wide at the start and end. The checked-in runner uses `Normal` priority. In the `AboveNormal` run, only the benchmark processes for both versions were reprioritized before measurement. Background load varied during measurement, so differences between rows cannot be attributed to priority alone.

[All runs](repeats.json) include build hashes and pairs of elapsed timer ticks and allocated bytes for both versions. Run order, timer frequency, iteration counts and checksums match the [main data file](measurements.json).

| Start (JST) | Commit | Priority | CPU use | Time limits met | Sync enumeration | Empty topic | 16 listeners | Subscribe, publish, dispose |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 12-27 19:54 | `d21d6d4` | Normal | 25% → 31% | 12/14 | 6,735.58 ns | 0.4220 ns | 27.88 ns | 45.90 ns |
| 12-27 20:02 | `d21d6d4` | AboveNormal | 58% → 24% | 14/14 | 5,605.24 ns | 0.3901 ns | 23.44 ns | 41.99 ns |
| 12-27 20:06 | `d21d6d4` | Normal | 76% → 66% | 13/14 | 6,124.19 ns | 0.4305 ns | 26.18 ns | 43.70 ns |
| 12-27 20:17 | `d21d6d4` | Normal | 11% → 32% | 13/14 | 7,717.53 ns | 0.4263 ns | 25.45 ns | 43.63 ns |

## Method

- The main table reports the run that started at 2026-12-27 20:02 JST with `AboveNormal` process priority for both versions.
- The ceilings are absolute. Relative changes use the local 2.0.0 measurements. The original prototype was unavailable, so some baselines, including incremental edits, differ from the proposal.
- For `AboveNormal` measurements we changed how the [runner](../../../benchmarks/Zendiator.V21Benchmarks/Run.ps1) starts each benchmark. We launched `dotnet` with `Start-Process -PassThru` and immediately set `$process.PriorityClass = "AboveNormal"`. The runner read the same JSON from standard output after each successful exit.
- Windows 11 x64 build 26300, Intel Core Ultra 7 258V, .NET SDK 11.0.100, .NET 11.0.0, Release, CPU mask `0xF`.
- The fixture used 2.0.0 commit `948a7ff424ca42711ab61602c1f4096275544604` and 2.1.0 commit `d21d6d43309f52ea92454224e6c6da236a161753`. Both builds used the same benchmark source.
- Each pair ran in separate processes, alternating AB and BA for eight pairs. Each case had eight excluded warmups with the same iteration count as the measured run and a minimum of 512 iterations.
- Both versions matched on iteration counts and checksums for 14 shared cases. Eight additional Pub/Sub cases checked delivery counts on 2.1.0. Allocation counters cover the entire process for streams that yield and the current thread for other cases.
- The JSON workload reads metadata captured at registration. It excludes HTTP transport and serialization. The incremental edit replaces a parsed syntax tree and reruns the generator. The 36.6 KB allocation ceiling uses 36,600 B.

[Reproduction instructions](../../../benchmarks/README.md) · [2.0.0 cross-library results](../2.0.0/report.md)
