# Zendiator 2.1.0 performance measurements

[日本語](report.ja.md) · [Per-pair timings, allocations and build hashes](measurements.json) · [Workload source](../../../benchmarks/Zendiator.V21Benchmarks/Program.cs)

On this machine, **12 of 14** workloads met the time and applicable allocation ceilings. All 12 workloads with allocation ceilings met them.

Synchronous `await foreach` took 31.1% less time than in 2.0.0. It took 10.688 µs against a 5.893 µs limit. With no subscribers, `PublishAsync` took 0.493 ns against a 0.480 ns limit.

## Measurements and targets

Each cell shows the median time and managed bytes per operation over eight runs. Time changes use the measured 2.0.0 baseline. The results use unrounded medians. Pub/Sub is new in 2.1. The FreeList prototype was unavailable, so those rows have no measured baseline.

| Workload | 2.0.0 | 2.1.0 | Time change | Target ceiling | Result |
| --- | ---: | ---: | ---: | ---: | --- |
| Three hooks, synchronous completion | 11.81 ns / 0 B | 3.28 ns / 0 B | -72.3% | 7.18 ns / 0 B | Met |
| New scope, three scoped hooks, first send, disposal | 403.43 ns / 832.12 B | 113.83 ns / 496 B | -71.8% | 171.27 ns / 496 B | Met |
| Stream, five maps, synchronous producer | 15,509.94 ns / 0 B | 10,688.43 ns / 0 B | -31.1% | 5,893.00 ns | Time over |
| Stream, five maps, producer yields | 451.29 µs / 30 B | 232.97 µs / 2.56 B | -48.4% | 259.20 µs | Met |
| Inline struct request union | 2.57 ns / 24.00 B | 0.941 ns / 0 B | -63.4% | 1.66 ns / 0 B | Met |
| Object dispatch across 64 request types | 57.37 ns / 0 B | 3.77 ns / 0 B | -93.4% | 7.14 ns / 0 B | Met |
| Read-only JSON metadata lookup | 31.23 ns / 0 B | 0.490 ns / 0 B | -98.4% | 1.87 ns / 0 B | Met |
| Incremental edit to 20 unrelated types | 153.57 µs / 73,228.38 B | 140.56 µs / 35,410.19 B | -8.5% | 300.00 µs / 36,600 B | Met |
| No subscribers | — | 0.493 ns / 0 B | — | 0.480 ns / 0 B | Time over |
| 16 async subscribers, synchronous completion | — | 26.43 ns / 0 B | — | 27.78 ns / 0 B | Met |
| 16 left after removing 48 of 64 | — | 26.38 ns / 0 B | — | 40.68 ns / 0 B | Met |
| Subscribe, publish, dispose | — | 45.59 ns / 0 B | — | 46.82 ns / 0 B | Met |
| Four subscribers, string key | — | 13.46 ns / 0 B | — | 17.97 ns / 0 B | Met |
| Four subscribers, integer key | — | 12.26 ns / 0 B | — | 26.43 ns / 0 B | Met |

The `SendObjectAsync` workload cycles evenly through 64 request types and checks each reply. It took 93.4% less time than in 2.0.0. With 17 or more request types, the first dynamic dispatch builds a 256-slot index from a `FrozenDictionary`. A type mismatch in the index falls back to an exact dictionary lookup.

## Stream consumption and scope costs

One stream operation produces 1,024 items, applies five maps to each item and checks the count and sum. The table above measures `await foreach`. The sink rows below use `ConsumeAsync`, which owns the cursor for the entire call. When the next item completes synchronously and the producer can safely run in the caller’s execution context, the sink path can skip per-item coordination.

| Workload | 2.0.0 | 2.1.0 | Time change |
| --- | ---: | ---: | ---: |
| Sink, five maps, synchronous producer | 23,435.54 ns / 0 B | 3,525.95 ns / 0 B | -85.0% |
| Sink, five maps, producer yields | 465.91 µs / 39.56 B | 203.94 µs / 3.38 B | -56.2% |
| Sync publisher, no subscribers | — | 0.391 ns / 0 B | — |
| Sync subscribe, publish, dispose | — | 41.66 ns / 0 B | — |
| Empty scope | 34.14 ns / 128 B | 28.01 ns / 128 B | -18.0% |
| Resolve stateless mediator and send | 53.82 ns / 128 B | 46.37 ns / 128 B | -13.9% |
| Resolve scoped handler and call directly | 80.92 ns / 336.01 B | 76.73 ns / 336.01 B | -5.2% |
| Resolve scoped mediator and send | 150.42 ns / 392.02 B | 151.14 ns / 384.01 B | +0.5% |

In a 151-route composition, creating a scope, resolving a stateless mediator and sending a request cost 128 B. Resolving a scoped mediator and sending a request added approximately 48 B over resolving and calling the scoped handler directly. The data file also includes separate distributions of 100,000 allocations per path and pair.

## Repeated measurements of the same commit

Another benchmark was active when the first run started. Ten of the 14 workloads met their time limits then and again when we repeated all eight pairs. The tables above and the JSON file report the second run. The four workloads below exceeded a time limit in at least one run.

| Workload | Earlier run | Second run |
| --- | ---: | ---: |
| Stream, five maps, synchronous producer | 12,953.44 ns / 0 B | 10,688.43 ns / 0 B |
| No subscribers | 0.684 ns / 0 B | 0.493 ns / 0 B |
| 16 async subscribers, synchronous completion | 30.71 ns / 0 B | 26.43 ns / 0 B |
| Subscribe, publish, dispose | 51.13 ns / 0 B | 45.59 ns / 0 B |

Before the change to skip redundant writes to empty fields on recycled subscriptions, a subscribe, publish and dispose cycle took 44.88 ns and 49.40 ns in two runs. Concurrent workloads differed, so these numbers alone cannot isolate the effect of the change.

The sink receives a callback for each item. Synchronous topics accept only synchronous subscribers. The time limits apply to the public enumerator and the async publisher.

## Method

- Windows 11 x64 build 26300, Intel Core Ultra 7 258V, .NET SDK 11.0.100, .NET 11.0.0, Release, CPU mask `0xF`.
- At the start and end of the second run on December 27, 2026, the process snapshots showed no other .NET benchmark. Other system activity could still have affected the results.
- The fixture used 2.0.0 commit `948a7ff424ca42711ab61602c1f4096275544604` and 2.1.0 commit `5cf685e81e692c5ae9ee4328cb9262bfab68aebf`. Both builds used the same benchmark source.
- Each pair ran in separate processes, alternating AB and BA for eight pairs. Each case had eight excluded warmups with the same iteration count as the measured run and a minimum of 512 iterations.
- Both versions matched on iteration counts and checksums for 14 shared cases. Eight additional Pub/Sub cases checked delivery counts on 2.1.0. Allocation counters cover the entire process for streams that yield and the current thread for other cases.
- The JSON workload reads metadata captured at registration. It excludes HTTP transport and serialization. The incremental edit replaces a parsed syntax tree and reruns the generator. The 36.6 KB allocation ceiling uses 36,600 B.

[Reproduction instructions](../../../benchmarks/README.md) · [2.0.0 cross-library results](../2.0.0/report.md)
