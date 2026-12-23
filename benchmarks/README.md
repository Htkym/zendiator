# Mediator performance comparison

[日本語](README.ja.md)

## Results by workload

We measured Release builds on Windows 11 x64 with BenchmarkDotNet 0.15.8, default JIT and workstation GC. For each runtime, the tables give the unrounded forward and reverse estimates equal weight and show mean time and allocated bytes per operation.

### .NET 10.0.14

| Workload | Zendiator 1.1.0 | Immediate.Handlers 4.3.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
|---|---:|---:|---:|---:|---:|---:|
| Send, 0 stages | 1.87 ns/op / 0 B/op | 9.66 ns/op / 0 B/op | 42.16 ns/op / 200 B/op | 45.89 ns/op / 64 B/op | 30.70 ns/op / 0 B/op | 31.71 ns/op / 0 B/op |
| Send, 5 stages | 6.01 ns/op / 0 B/op | 17.00 ns/op / 0 B/op | 151.57 ns/op / 1,016 B/op | 94.64 ns/op / 544 B/op | 39.08 ns/op / 0 B/op | 170.68 ns/op / 0 B/op |
| Resolve again in the same scope and send, 0 stages | 32.15 ns/op / 0 B/op | 40.69 ns/op / 0 B/op | 67.86 ns/op / 200 B/op | 86.95 ns/op / 64 B/op | 56.11 ns/op / 0 B/op | 68.23 ns/op / 0 B/op |
| Resolve again in the same scope and send, 5 stages | 45.08 ns/op / 0 B/op | 56.56 ns/op / 0 B/op | 188.21 ns/op / 1,016 B/op | 140.23 ns/op / 544 B/op | 68.84 ns/op / 0 B/op | 209.52 ns/op / 0 B/op |
| Create a scope, send once and dispose, 5 stages | 111.88 ns/op / 560 B/op | 138.90 ns/op / 568 B/op | 301.72 ns/op / 1,400 B/op | 207.96 ns/op / 920 B/op | 768.95 ns/op / 1,712 B/op | 413.59 ns/op / 856 B/op |
| Notify 16 synchronous subscribers | 132.19 ns/op / 0 B/op | N/A | 1,259.98 ns/op / 4,784 B/op | 215.36 ns/op / 0 B/op | 183.59 ns/op / 0 B/op | 854.54 ns/op / 0 B/op |
| Stream, all 1,024 items, 5 stages, sync | 13,413.96 ns/op / 928 B/op | 111,922.76 ns/op / 1,105 B/op | 200,448.54 ns/op / 3,594 B/op | 119,618.27 ns/op / 1,690 B/op | 110,877.93 ns/op / 1,105 B/op | 123,011.08 ns/op / 1,808 B/op |
| Stream, all 1,024 items, 5 stages, async | 162,633.40 ns/op / 1,586 B/op | 278,679.04 ns/op / 1,754 B/op | 563,010.41 ns/op / 4,725 B/op | 266,700.60 ns/op / 2,339 B/op | 268,451.37 ns/op / 1,755 B/op | 357,104.59 ns/op / 2,538.5 B/op |
| Stream, 1 of 16 items, 5 stages, sync | 316.08 ns/op / 928 B/op | 337.91 ns/op / 1,104 B/op | 975.99 ns/op / 3,592 B/op | 440.55 ns/op / 1,688 B/op | 373.98 ns/op / 1,104 B/op | 770.00 ns/op / 1,808 B/op |
| Stream, 1 of 16 items, 5 stages, async | 2,168.64 ns/op / 1,256 B/op | 2,486.98 ns/op / 1,752 B/op | 3,783.40 ns/op / 4,720 B/op | 2,625.07 ns/op / 2,336 B/op | 2,529.56 ns/op / 1,752 B/op | 3,207.54 ns/op / 2,536 B/op |
| Short-circuit at first of 3 stages, warm | 4.36 ns/op / 0 B/op | 4.91 ns/op / 0 B/op | 94.39 ns/op / 704 B/op | 60.59 ns/op / 496 B/op | 31.61 ns/op / 0 B/op | 61.55 ns/op / 384 B/op |
| Async hooks, successful first call | 873.76 ns/op / 448 B/op | 1,350.41 ns/op / 504 B/op | 1,308.76 ns/op / 1,352 B/op | 1,450.38 ns/op / 872 B/op | 1,124.43 ns/op / 560 B/op | 1,882.40 ns/op / 856 B/op |
| Async hooks, successful warm call | 31.83 ns/op / 0 B/op | 50.42 ns/op / 0 B/op | 553.02 ns/op / 944 B/op | 517.12 ns/op / 496 B/op | 68.40 ns/op / 0 B/op | 539.21 ns/op / 480 B/op |
| Async hooks, outer hook fails on first call | 4,808.26 ns/op / 1,680 B/op | 9,587.27 ns/op / 3,808 B/op | 8,985.56 ns/op / 3,416 B/op | 8,469.66 ns/op / 3,216 B/op | 7,950.47 ns/op / 2,968 B/op | 12,027.94 ns/op / 4,872 B/op |

### .NET 11.0.0

| Workload | Zendiator 1.1.0 | Immediate.Handlers 4.3.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
|---|---:|---:|---:|---:|---:|---:|
| Send, 0 stages | 1.35 ns/op / 0 B/op | 8.96 ns/op / 0 B/op | 42.52 ns/op / 192 B/op | 43.23 ns/op / 56 B/op | 32.66 ns/op / 0 B/op | 33.47 ns/op / 0 B/op |
| Send, 5 stages | 5.58 ns/op / 0 B/op | 17.68 ns/op / 0 B/op | 146.31 ns/op / 968 B/op | 91.60 ns/op / 496 B/op | 38.47 ns/op / 0 B/op | 172.07 ns/op / 0 B/op |
| Resolve again in the same scope and send, 0 stages | 32.86 ns/op / 0 B/op | 40.55 ns/op / 0 B/op | 66.94 ns/op / 192 B/op | 74.63 ns/op / 56 B/op | 62.51 ns/op / 0 B/op | 67.78 ns/op / 0 B/op |
| Resolve again in the same scope and send, 5 stages | 35.33 ns/op / 0 B/op | 53.23 ns/op / 0 B/op | 189.44 ns/op / 968 B/op | 132.93 ns/op / 496 B/op | 68.89 ns/op / 0 B/op | 207.55 ns/op / 0 B/op |
| Create a scope, send once and dispose, 5 stages | 121.99 ns/op / 560 B/op | 151.55 ns/op / 568 B/op | 261.59 ns/op / 1,352 B/op | 223.52 ns/op / 872 B/op | 641.77 ns/op / 1,712 B/op | 476.41 ns/op / 856 B/op |
| Notify 16 synchronous subscribers | 153.33 ns/op / 0 B/op | N/A | 1,214.13 ns/op / 4,392 B/op | 268.13 ns/op / 0 B/op | 225.49 ns/op / 0 B/op | 932.03 ns/op / 0 B/op |
| Stream, all 1,024 items, 5 stages, sync | 15,538.17 ns/op / 928 B/op | 122,330.49 ns/op / 1,104.25 B/op | 238,457.20 ns/op / 3,498.25 B/op | 121,508.98 ns/op / 1,641 B/op | 117,097.23 ns/op / 1,105.25 B/op | 137,755.77 ns/op / 1,768.5 B/op |
| Stream, all 1,024 items, 5 stages, async | 187,657.38 ns/op / 1,577.5 B/op | 348,293.26 ns/op / 1,754.75 B/op | 612,796.47 ns/op / 4,630 B/op | 354,806.01 ns/op / 2,292 B/op | 330,466.29 ns/op / 1,757.25 B/op | 373,062.62 ns/op / 2,499.25 B/op |
| Stream, 1 of 16 items, 5 stages, sync | 318.41 ns/op / 928 B/op | 357.92 ns/op / 1,104 B/op | 925.93 ns/op / 3,496 B/op | 455.65 ns/op / 1,640 B/op | 357.40 ns/op / 1,104 B/op | 728.46 ns/op / 1,768 B/op |
| Stream, 1 of 16 items, 5 stages, async | 3,579.32 ns/op / 1,256 B/op | 4,168.22 ns/op / 1,752 B/op | 5,763.09 ns/op / 4,624 B/op | 4,444.29 ns/op / 2,288 B/op | 4,463.59 ns/op / 1,752 B/op | 4,868.46 ns/op / 2,496 B/op |
| Short-circuit at first of 3 stages, warm | 4.62 ns/op / 0 B/op | 5.55 ns/op / 0 B/op | 102.27 ns/op / 672 B/op | 65.81 ns/op / 464 B/op | 34.39 ns/op / 0 B/op | 72.17 ns/op / 360 B/op |
| Async hooks, successful first call | 947.91 ns/op / 448 B/op | 1,063.97 ns/op / 504 B/op | 1,454.53 ns/op / 1,312 B/op | 1,268.92 ns/op / 776 B/op | 1,207.28 ns/op / 560 B/op | 1,409.94 ns/op / 824 B/op |
| Async hooks, successful warm call | 38.51 ns/op / 0 B/op | 53.78 ns/op / 0 B/op | 667.17 ns/op / 912 B/op | 591.66 ns/op / 464 B/op | 78.57 ns/op / 0 B/op | 621.67 ns/op / 456 B/op |
| Async hooks, outer hook fails on first call | 5,592.44 ns/op / 1,850 B/op | 10,048.00 ns/op / 3,808 B/op | 8,483.61 ns/op / 3,352 B/op | 7,438.69 ns/op / 3,184 B/op | 7,456.74 ns/op / 2,968 B/op | 12,106.60 ns/op / 4,848 B/op |

`N/A` denotes the inapplicable Immediate.Handlers notification result. [Unrounded results and run evidence (JSON)](../docs/benchmarks/1.1.0/comparison.json)

## Run provenance

The 56 runtime, order and workload cells include 45 reused from the earlier r7 run, 10 .NET 11 reverse cells that pair an r7 initial observation with a new follow-up, and one .NET 11 forward cell collected anew. Those reverse cells combine measurements from Zendiator DLLs with different SHA-256 hashes, built from the same product source. A directional value averages the initial and follow-up observations when both are available and uses the initial observation otherwise. [Accepted benchmark source at `290b7a5737f1d20e323444fd51481df0f79c44b5`](https://github.com/Htkym/zendiator/commit/290b7a5737f1d20e323444fd51481df0f79c44b5)

The new forward cell measures synchronous early exit after one of 16 stream items. Its initial run started with Immediate.Handlers (0058), then Zendiator (0061), ahead of the other four libraries. The follow-up used the original forward relative order for all six libraries.

The rankings use the unrounded point estimates. The 99.9% BenchmarkDotNet confidence intervals belong to individual observations. Statistical significance for the combined estimates would require a separate analysis.

## What the workloads include

All workloads register services and build the DI provider before timing begins. The five-stage Send workload uses five synchronous Before hooks in Zendiator. Each returns the original request. Send uses an already resolved mediator unless the row includes scope creation or resolution. In the short-circuit case the first middleware returns before the handler runs. The async hook APIs complete synchronously in these workloads. The first-call hook measurements include resolving the mediator in an existing scope.

Full stream enumeration reads 1,024 items. Early exit reads the first of 16 items and includes disposal. Zendiator uses a named cursor, which the five middleware stages forward. Competitors use compiler-generated iterators that enumerate and yield items at each stage. The timings include the cost of those different input implementations. Every asynchronous input executes one `Task.Yield()` per item. The Zendiator cursor in this run marks its asynchronous helper with `[GeneratePooledProducer]`, available since 1.0.0. [Producer example](../docs/pooled-producer.md)

## Run the v2 comparison

Use Python 3.12 or later, .NET SDK 11.0.100 and the x64 .NET 11.0.0 runtime. Start in the root of a clean checkout. Choose a new output directory outside the checkout.

```powershell
$driver = 'benchmarks/Zendiator.UseCaseBenchmarks/run_interleaved.py'
python $driver --paired --output ../zendiator-paired
```

The driver restores locked packages, builds one BenchmarkDotNet host per suite and checks the compiled binaries before timing. It runs the [83 combinations](representative.json) in six rounds, reversing the order after each round. Each observation uses a fresh process, workstation GC and no CPU affinity. BenchmarkDotNet runs 10 warmup iterations and 12 measurement iterations with a requested duration of 125 ms. Cold hook iterations use 16,384 fresh scopes.

Read `paired.json` for each round's time and allocation, the mean, the median and the time range. The output directory also contains the compiled programs, validation results, process identities, assembly hashes and raw logs. To resume an interrupted run, repeat the command with `--resume`.

The v2 comparison uses scoped receivers for all six libraries in the hook and short-circuit workloads. Zendiator generates its stream cursor from the same iterator body that peers use. All full and early-exit consumers use the pooled `ValueTask` method builder. The driver also checks the results against Zendiator's hand-written cursor.

For a separate run with per-case builds and retained child artifacts, omit `--paired`. This profile pins one logical processor and uses 20 warmups and 12 measurement iterations at a requested 500 ms each.

```powershell
python $driver --output ../zendiator-forward
python $driver --output ../zendiator-reverse --reverse
```

Select `--runtime 10.0.16` to use .NET 10 with the same SDK. Use `--expect-sdk` to pin a different installed SDK selected by `dotnet --version`.

[1.0.1 results (CSV)](results/f2973af-representative-summary.csv) · [1.0.0 control run (CSV)](results/8140637-allocation-baseline.csv) · [1.0.0 prerelease results (CSV)](results/0d53c53-representative-summary.csv)

## Run the Union comparison

Run the separate Union benchmarks from `benchmarks/UnionComparison`. Its `global.json` selects the .NET 11 SDK. Install .NET 11.0.0 to run the benchmarks.

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

The default uses project references. To measure packages, set `ZENDIATOR_BENCH_PACKAGE_FEED` to a flat or hierarchical NuGet directory or a NuGet v3 HTTPS service-index URL, and set `ZENDIATOR_BENCH_PACKAGE_VERSION` to the exact version. The build downloads both Zendiator packages directly from that source and compares their SHA-256 hashes with the archives resolved by restore. [NuGet package download](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-package-download)
