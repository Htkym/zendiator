# Zendiator 2.1.0 performance measurements

[日本語](report.ja.md) · [Per-pair timings, allocations and build hashes](measurements.json) · [Workload source](../../../benchmarks/Zendiator.V21Benchmarks/Program.cs)

On this machine, **12 of 14** workloads met the time and applicable allocation ceilings. All 12 workloads with allocation ceilings met them.

Synchronous enumeration with `await foreach` took 30.5% less time than in 2.0.0. It still took 10.84 µs against a 5.893 µs ceiling. With no subscribers, `PublishAsync` took 0.492 ns against a 0.480 ns ceiling.

## Measurements and targets

Each cell shows the median time and managed bytes per operation over eight runs. Time changes use the measured 2.0.0 baseline. The results use unrounded medians. Pub/Sub is new in 2.1. The FreeList prototype was unavailable, so those rows have no measured baseline.

| Workload | 2.0.0 | 2.1.0 | Time change | Target ceiling | Result |
| --- | ---: | ---: | ---: | ---: | --- |
| Three hooks, synchronous completion | 11.84 ns / 0 B | 3.23 ns / 0 B | -72.8% | 7.18 ns / 0 B | Met |
| New scope, three scoped hooks, first send, disposal | 386.51 ns / 832.12 B | 113.43 ns / 496 B | -70.7% | 171.27 ns / 496 B | Met |
| Stream, five maps, synchronous producer | 15,594.49 ns / 0 B | 10,839.02 ns / 0 B | -30.5% | 5,893.00 ns | Time over |
| Stream, five maps, producer yields | 449.54 µs / 37.25 B | 214.88 µs / 2.56 B | -52.2% | 259.20 µs | Met |
| Inline struct request union | 2.61 ns / 24.00 B | 0.952 ns / 0 B | -63.5% | 1.66 ns / 0 B | Met |
| Object dispatch across 64 request types | 57.06 ns / 0 B | 3.77 ns / 0 B | -93.4% | 7.14 ns / 0 B | Met |
| Read-only JSON metadata lookup | 31.61 ns / 0 B | 0.501 ns / 0 B | -98.4% | 1.87 ns / 0 B | Met |
| Incremental edit to 20 unrelated types | 159.70 µs / 73,228.38 B | 144.59 µs / 35,410.19 B | -9.5% | 300.00 µs / 36,600 B | Met |
| No subscribers | — | 0.492 ns / 0 B | — | 0.480 ns / 0 B | Time over |
| 16 async subscribers, synchronous completion | — | 25.98 ns / 0 B | — | 27.78 ns / 0 B | Met |
| 16 left after removing 48 of 64 | — | 26.92 ns / 0 B | — | 40.68 ns / 0 B | Met |
| Subscribe, publish, dispose | — | 44.88 ns / 0 B | — | 46.82 ns / 0 B | Met |
| Four subscribers, string key | — | 13.13 ns / 0 B | — | 17.97 ns / 0 B | Met |
| Four subscribers, integer key | — | 12.03 ns / 0 B | — | 26.43 ns / 0 B | Met |

The `SendObjectAsync` workload cycles evenly through 64 request types and checks each reply. It took 93.4% less time than in 2.0.0. With 17 or more request types, the first dynamic dispatch builds a 256-slot index from a `FrozenDictionary`. A type mismatch in the index falls back to an exact dictionary lookup.

## Stream consumption and scope costs

One stream operation produces 1,024 items, applies five maps to each item and checks the count and sum. The table above measures `await foreach`. The sink rows below use `ConsumeAsync`, which owns the cursor for the entire call. When the next item completes synchronously and the producer can safely run in the caller’s execution context, the sink path can skip per-item coordination.

| Workload | 2.0.0 | 2.1.0 | Time change |
| --- | ---: | ---: | ---: |
| Sink, five maps, synchronous producer | 22,788.89 ns / 0 B | 3,266.44 ns / 0 B | -85.7% |
| Sink, five maps, producer yields | 469.02 µs / 52.56 B | 210.04 µs / 3.38 B | -55.2% |
| Sync publisher, no subscribers | — | 0.368 ns / 0 B | — |
| Sync subscribe, publish, dispose | — | 42.26 ns / 0 B | — |
| Empty scope | 34.66 ns / 128 B | 27.33 ns / 128 B | -21.1% |
| Resolve stateless mediator and send | 49.28 ns / 128 B | 46.16 ns / 128 B | -6.3% |
| Resolve scoped handler and call directly | 80.18 ns / 336.01 B | 74.97 ns / 336.01 B | -6.5% |
| Resolve scoped mediator and send | 146.84 ns / 392.01 B | 146.67 ns / 384.01 B | -0.1% |

In a 151-route composition, creating a scope, resolving a stateless mediator and sending a request cost 128 B. Resolving a scoped mediator and sending a request added approximately 48 B over resolving and calling the scoped handler directly. The data file also includes separate distributions of 100,000 allocations per path and pair.

The synchronous stream took 3.27 µs through a sink. With no subscribers, `ISyncPublisher<T>.Publish` took 0.368 ns. The sink receives one callback per item, and synchronous topics accept only synchronous subscribers. The target table scores the public enumerator and the async publisher separately from these additional cases.

## Method

- Windows 11 x64 build 26300, Intel Core Ultra 7 258V, .NET SDK 11.0.100, .NET 11.0.0, Release, CPU mask `0xF`.
- A separate benchmark used about one CPU core during the December 27, 2026 run. Results can vary with system load.
- The fixture used 2.0.0 commit `948a7ff424ca42711ab61602c1f4096275544604` and 2.1.0 commit `97e73414e911cb1b33a1fe3973c3280ba0b07805`. Both builds used the same benchmark source.
- Each pair ran in separate processes, alternating AB and BA for eight pairs. Each case had eight excluded warmups with the same iteration count as the measured run and a minimum of 512 iterations.
- Both versions matched on iteration counts and checksums for 14 shared cases. Eight additional Pub/Sub cases checked delivery counts on 2.1.0. Allocation counters cover the entire process for streams that yield and the current thread for other cases.
- The JSON workload reads metadata captured at registration. It excludes HTTP transport and serialization. The incremental edit replaces a parsed syntax tree and reruns the generator. The 36.6 KB allocation ceiling uses 36,600 B.

[Reproduction instructions](../../../benchmarks/README.md) · [2.0.0 cross-library results](../2.0.0/report.md)
