# Mediator performance comparison

[日本語](README.ja.md) · [Release measurements](../docs/benchmarks/2.0.0/report.md) · [Observations and build hashes](../docs/benchmarks/2.0.0/comparison.json)

## Results by workload

Each cell gives mean time and managed bytes allocated per operation. We measured Release builds on Windows 11 x64, Intel Core Ultra 7 258V, with BenchmarkDotNet 0.15.8, default JIT and workstation GC. All measured processes used logical CPUs 0–3, the four performance cores on this machine. A dash means that Immediate.Handlers has no corresponding notification operation.

### .NET 11.0.1

| Workload | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Send, 0 stages | 0.88 ns / 0 B | 7.94 ns / 0 B | 37.01 ns / 192 B | 38.96 ns / 56 B | 30.12 ns / 0 B | 28.41 ns / 0 B |
| Send, 5 stages | 3.30 ns / 0 B | 16.28 ns / 0 B | 132.83 ns / 968 B | 83.07 ns / 496 B | 35.69 ns / 0 B | 160.17 ns / 0 B |
| Resolve again in the same scope and send, 0 stages | 26.17 ns / 0 B | 32.91 ns / 0 B | 57.72 ns / 192 B | 67.90 ns / 56 B | 52.09 ns / 0 B | 55.92 ns / 0 B |
| Resolve again in the same scope and send, 5 stages | 27.20 ns / 0 B | 37.80 ns / 0 B | 162.10 ns / 968 B | 109.31 ns / 496 B | 62.06 ns / 0 B | 178.35 ns / 0 B |
| Create a scope, send once and dispose, 5 stages | 72.13 ns / 344 B | 122.77 ns / 568 B | 208.33 ns / 1,352 B | 182.54 ns / 872 B | 575.52 ns / 1,712 B | 418.51 ns / 856 B |
| Notify 16 synchronous subscribers | 137.92 ns / 0 B | — | 865.21 ns / 4,392 B | 194.85 ns / 0 B | 158.16 ns / 0 B | 676.41 ns / 0 B |
| Stream, all 1,024 items, 5 stages, sync | 11,159.61 ns / 0 B | 88,736.20 ns / 1,104 B | 182,763.90 ns / 3,496 B | 89,633.34 ns / 1,640 B | 89,389.39 ns / 1,104 B | 106,101.77 ns / 1,768 B |
| Stream, all 1,024 items, 5 stages, async | 325,638.50 ns / 0 B | 603,249.68 ns / 1,584 B | 1,003,522.19 ns / 4,456 B | 615,719.04 ns / 2,120 B | 622,308.34 ns / 1,584 B | 685,413.60 ns / 2,328 B |
| Stream, 1 of 16 items, 5 stages, sync | 86.19 ns / 0 B | 269.65 ns / 1,104 B | 733.42 ns / 3,496 B | 351.81 ns / 1,640 B | 288.06 ns / 1,104 B | 565.40 ns / 1,768 B |
| Stream, 1 of 16 items, 5 stages, async | 838.89 ns / <0.01 B | 1,651.38 ns / 1,582.49 B | 2,879.64 ns / 4,441.13 B | 1,845.67 ns / 2,117.69 B | 1,737.02 ns / 1,581.75 B | 2,413.07 ns / 2,323.31 B |
| Short-circuit at first of 3 stages, warm | 1.55 ns / 0 B | 4.52 ns / 0 B | 88.04 ns / 552 B | 79.43 ns / 320 B | 28.74 ns / 0 B | 107.48 ns / 288 B |
| Async hooks, successful first call | 666.34 ns / 792 B | 775.06 ns / 864 B | 1,425.54 ns / 1,616 B | 885.73 ns / 1,136 B | 871.09 ns / 920 B | 782.75 ns / 1,128 B |
| Async hooks, successful warm call | 21.94 ns / 0 B | 43.63 ns / 0 B | 166.40 ns / 768 B | 116.28 ns / 320 B | 59.85 ns / 0 B | 188.10 ns / 360 B |
| Async hooks, outer hook fails on first call | 5,831.22 ns / 2,032 B | 8,334.93 ns / 4,168.24 B | 7,221.68 ns / 3,712.19 B | 6,182.15 ns / 3,544.13 B | 6,253.78 ns / 3,328 B | 9,810.03 ns / 5,208.29 B |

### .NET 10.0.16

| Workload | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Send, 0 stages | 1.35 ns / 0 B | 8.71 ns / 0 B | 40.57 ns / 200 B | 39.27 ns / 64 B | 29.68 ns / 0 B | 31.33 ns / 0 B |
| Send, 5 stages | 4.41 ns / 0 B | 17.61 ns / 0 B | 140.88 ns / 1,016 B | 92.41 ns / 544 B | 37.01 ns / 0 B | 158.79 ns / 0 B |
| Resolve again in the same scope and send, 0 stages | 25.85 ns / 0 B | 43.00 ns / 0 B | 61.53 ns / 200 B | 73.06 ns / 64 B | 54.44 ns / 0 B | 65.53 ns / 0 B |
| Resolve again in the same scope and send, 5 stages | 36.43 ns / 0 B | 50.75 ns / 0 B | 164.17 ns / 1,016 B | 123.96 ns / 544 B | 61.88 ns / 0 B | 194.36 ns / 0 B |
| Create a scope, send once and dispose, 5 stages | 76.13 ns / 344 B | 131.90 ns / 568 B | 243.15 ns / 1,400 B | 188.17 ns / 920 B | 555.31 ns / 1,712 B | 339.68 ns / 856 B |
| Notify 16 synchronous subscribers | 147.52 ns / 0 B | — | 1,008.72 ns / 4,784 B | 201.63 ns / 0 B | 171.25 ns / 0 B | 763.86 ns / 0 B |
| Stream, all 1,024 items, 5 stages, sync | 12,508.21 ns / 0 B | 96,342.88 ns / 1,104 B | 190,204.46 ns / 3,592 B | 96,211.06 ns / 1,688 B | 102,458.69 ns / 1,104 B | 111,311.03 ns / 1,808 B |
| Stream, all 1,024 items, 5 stages, async | 223,023.18 ns / 7.01 B | 601,737.56 ns / 1,584 B | 980,682.99 ns / 4,552 B | 603,873.17 ns / 2,168 B | 598,397.77 ns / 1,584 B | 654,896.94 ns / 2,368 B |
| Stream, 1 of 16 items, 5 stages, sync | 96.12 ns / 0 B | 288.90 ns / 1,104 B | 801.41 ns / 3,592 B | 382.23 ns / 1,688 B | 315.43 ns / 1,104 B | 621.32 ns / 1,808 B |
| Stream, 1 of 16 items, 5 stages, async | 868.48 ns / <0.01 B | 1,575.52 ns / 1,583.22 B | 2,524.20 ns / 4,549.78 B | 1,764.81 ns / 2,167.04 B | 1,632.41 ns / 1,583.29 B | 2,069.56 ns / 2,366.94 B |
| Short-circuit at first of 3 stages, warm | 2.08 ns / 0 B | 5.06 ns / 0 B | 95.93 ns / 584 B | 88.79 ns / 352 B | 30.10 ns / 0 B | 114.74 ns / 312 B |
| Async hooks, successful first call | 714.61 ns / 792 B | 755.98 ns / 864 B | 1,421.37 ns / 1,648 B | 1,241.47 ns / 1,168 B | 923.47 ns / 920 B | 1,262.34 ns / 1,152 B |
| Async hooks, successful warm call | 25.37 ns / 0 B | 49.70 ns / 0 B | 177.18 ns / 800 B | 132.18 ns / 352 B | 69.88 ns / 0 B | 200.14 ns / 384 B |
| Async hooks, outer hook fails on first call | 6,793.94 ns / 2,584 B | 9,505.66 ns / 4,168.24 B | 7,504.55 ns / 3,744.14 B | 6,993.67 ns / 3,576.18 B | 7,134.67 ns / 3,328 B | 10,898.67 ns / 5,232.28 B |

The driver takes six observations per case, alternating forward and reverse order. Each observation uses a new process. Small differences in means may reflect variation between processes. The [data file](../docs/benchmarks/2.0.0/comparison.json) gives all six times and allocations per case. A positive allocation below 0.01 B/op is shown as `<0.01 B`. The memory diagnoser counts managed allocations within its measurement interval, including activity on worker threads.

## What runs inside each measurement

- The application builds its service provider before timing. Send uses a resolved mediator unless the row names a resolution or scope boundary. Each of the five synchronous Before methods runs the shared workload and returns the request.
- Notification delivers to 16 synchronous subscribers. The short-circuit case returns from the first of three stages. The handler must remain uncalled.
- Stream enumeration reads 1,024 items or exits after one of 16, including disposal. Every asynchronous producer executes `Task.Yield()` per item. Zendiator lowers the iterator body to a reusable cursor. The other adapters use their respective streaming APIs and compiler-generated iterators. All consumers use pooled ValueTask builders. The driver checks the generated cursor against a hand-written source.
- Async hook methods complete synchronously in this comparison. There are three scoped hooks and one scoped handler. The first call includes resolving the entry point in an existing scope. Each cold iteration uses 16,384 fresh scopes. The failure row throws inside the outer Before callback, runs its error and exit callbacks and skips the handler. The [separate suspension probe](#measure-suspending-calls-and-allocations) actually suspends on every request.

Scope creation and disposal are outside the hook timer. The libraries activate dependencies at different times. On outer failure, Zendiator creates one receiver, MediatR and Foundatio create three, and the other libraries create four. The DispatchR adapter registers an alias that causes its outer hook to receive two dispose calls. All other receivers are disposed once. These observations describe the [tested bindings](HPeerComparison/HAdapters.cs). The [validation code](HPeerComparison/HValidation.cs) records activation identities and checks the call order.

## Reproduce the comparison

Use Python 3.12 or later and a clean checkout of the source commit recorded in the data file. Run from the repository root. Choose fresh output directories outside the checkout. Use SDK 11.0.101 with runtime 11.0.1 for the first command and SDK 11.0.100 with runtime 10.0.16 for the second. Select the corresponding `dotnet` host on PATH before each run. Verify the selection with `dotnet --version` and `dotnet --list-runtimes`.

```powershell
$driver = 'benchmarks/Zendiator.UseCaseBenchmarks/run_interleaved.py'
python $driver --paired --runtime 11.0.1 --affinity 0xF --output ../paired-11
python $driver --paired --runtime 10.0.16 --affinity 0xF --output ../paired-10
```

An affinity mask depends on the host. Identify equivalent cores on your machine or omit `--affinity` for an unrestricted run. The driver checks each child's CPU mask at setup and exit. Use `--expect-sdk` to choose a different installed SDK. The runtime version must match exactly.

The driver restores locked packages and builds one BenchmarkDotNet host per suite. It validates the binaries before timing [83 library and workload pairs](representative.json) over six rounds. Each process uses 10 warmup iterations and 12 measurement iterations with a requested duration of 125 ms. The cold hook workloads use fixed invocation counts.

The output includes `paired.json`, the execution plan, process identities, assembly hashes, validation traces and raw logs. Resume an interrupted run with the original arguments and `--resume`. For the separate profile with per-case builds, omit both `--paired` and `--affinity`. That profile uses one logical processor, 20 warmups and 12 measurement iterations of 500 ms each. Use a fresh directory for a reverse-order run with `--reverse`.

## Measure suspending calls and allocations

Use a .NET 11 SDK and runtime. The first run uses a single-thread synchronization context that verifies each suspension before resuming it. The second uses the thread pool and reports CSV with elapsed time, checksum-validated execution counts and allocations. The probe also covers the 151-route fixture, response unions and disabled telemetry.

```powershell
$project = 'benchmarks/Zendiator.V2Benchmarks'
dotnet build $project -c Release
dotnet "$project/bin/Release/net11.0/Zendiator.V2Benchmarks.dll" --allocations
dotnet "$project/bin/Release/net11.0/Zendiator.V2Benchmarks.dll"
```

[Probe source](Zendiator.V2Benchmarks/Program.cs) · [Allocation checks](Zendiator.V2Benchmarks/AllocationChecks.cs) · [How to read the results](../docs/benchmarks/2.0.0/report.md)

## Earlier releases

[1.1.0 comparison](../docs/benchmarks/1.1.0/comparison.json) · [1.0.1 results](results/f2973af-representative-summary.csv) · [1.0.0 control](results/8140637-allocation-baseline.csv) · [1.0.0 prerelease](results/0d53c53-representative-summary.csv)

## Run the Union comparison

Run the separate Union benchmarks from `benchmarks/UnionComparison`. Its `global.json` selects the .NET 11 SDK. Install .NET 11.0.0 to run the benchmarks.

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

The default uses project references. To measure packages, set `ZENDIATOR_BENCH_PACKAGE_FEED` to a flat or hierarchical NuGet directory or a NuGet v3 HTTPS service-index URL, and set `ZENDIATOR_BENCH_PACKAGE_VERSION` to the exact version. The build downloads both Zendiator packages directly from that source and compares their SHA-256 hashes with the archives resolved by restore. [NuGet package download](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-package-download)
