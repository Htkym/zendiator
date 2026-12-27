# Zendiator benchmarks

[日本語](README.ja.md) · [2.1.0 results](../docs/benchmarks/2.1.0/report.md) · [All paired measurements](../docs/benchmarks/2.1.0/measurements.json)

## Compare 2.1.0 with 2.0.0

Use Windows x64, .NET SDK 11.0.100 and runtimes 10.0.16 and 11.0.0. Check the same limits separately on each runtime. Record any competing CPU load. Run from the repository root with a clean checkout of `v2.0.0` and a new output directory.

```powershell
git worktree add --detach ../zendiator-base v2.0.0
foreach ($framework in 'net10.0', 'net11.0') {
    $out = "../zendiator-pairs-$framework"
    ./benchmarks/Zendiator.V21Benchmarks/Run.ps1 -Framework $framework -BaselineRoot ../zendiator-base -OutputDir $out
    python -I -B ./benchmarks/Zendiator.V21Benchmarks/analyze.py $out
}
```

For a correctness check, add `-ValidateOnly` to `Run.ps1` and skip the analysis. This checks 14 common cases and eight Pub/Sub cases. A full run measures eight pairs. `builds.json` records commits and DLL hashes, `samples.csv` contains the measurements, and the per-process JSON files include warmups and allocation distributions. `analyze.py` verifies the DLL hashes and samples, then writes medians and target results to `measurements.json`.

Pass `--generated-unions` to the 2.1.0 executable to measure [construction and dispatch](Zendiator.V21Benchmarks/GeneratedUnionChecks.cs). Each generated form constructs a new value and calls `Send` 16 million times, alternating cases with a different payload each time. Each checksum is −16,000,000. The existing hand-written union case uses prebuilt inputs.

```powershell
foreach ($framework in 'net10.0', 'net11.0') {
    dotnet "../zendiator-pairs-$framework/candidate/bin/Zendiator.V21Benchmarks/release/Zendiator.V21Benchmarks.dll" --generated-unions
}
```

## Zendiator 2.0.0 mediator benchmarks for .NET 10 and .NET 11

[日本語](README.ja.md) · [Release measurements](../docs/benchmarks/2.0.0/report.md) · [Six observations per case and build hashes](../docs/benchmarks/2.0.0/comparison.json) · [Workload matrix](representative.json)

Zendiator had the lowest mean time and the lowest or tied managed allocation in each of the 14 workloads on both runtimes. These results describe the tested adapters, hardware and workload sizes. Small timing differences can fall within run-to-run variation.

## Results by workload

Each cell shows mean time and managed bytes allocated per operation. A positive allocation below 0.01 B/op appears as `<0.01 B`. The dash marks the missing notification equivalent in Immediate.Handlers.

BenchmarkDotNet 0.15.8, Windows 11 x64, Intel Core Ultra 7 258V, Release, default JIT and workstation GC. All libraries ran on logical CPUs 0–3, the four performance cores of this machine. Six fresh processes per case alternated the library order.

### .NET 11.0.1

| Workload | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 0.88 ns / 0 B | 7.94 ns / 0 B | 37.01 ns / 192 B | 38.96 ns / 56 B | 30.12 ns / 0 B | 28.41 ns / 0 B |
| SendAsync, 5 stages | 3.30 ns / 0 B | 16.28 ns / 0 B | 132.83 ns / 968 B | 83.07 ns / 496 B | 35.69 ns / 0 B | 160.17 ns / 0 B |
| Resolve again and send, 0 stages | 26.17 ns / 0 B | 32.91 ns / 0 B | 57.72 ns / 192 B | 67.90 ns / 56 B | 52.09 ns / 0 B | 55.92 ns / 0 B |
| Resolve again and send, 5 stages | 27.20 ns / 0 B | 37.80 ns / 0 B | 162.10 ns / 968 B | 109.31 ns / 496 B | 62.06 ns / 0 B | 178.35 ns / 0 B |
| New scope, one send, dispose, 5 stages | 72.13 ns / 344 B | 122.77 ns / 568 B | 208.33 ns / 1,352 B | 182.54 ns / 872 B | 575.52 ns / 1,712 B | 418.51 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 137.92 ns / 0 B | — | 865.21 ns / 4,392 B | 194.85 ns / 0 B | 158.16 ns / 0 B | 676.41 ns / 0 B |
| Stream 1,024 items, sync, 5 stages | 11,159.61 ns / 0 B | 88,736.20 ns / 1,104 B | 182,763.90 ns / 3,496 B | 89,633.34 ns / 1,640 B | 89,389.39 ns / 1,104 B | 106,101.77 ns / 1,768 B |
| Stream 1,024 items, async, 5 stages | 325,638.50 ns / 0 B | 603,249.68 ns / 1,584 B | 1,003,522.19 ns / 4,456 B | 615,719.04 ns / 2,120 B | 622,308.34 ns / 1,584 B | 685,413.60 ns / 2,328 B |
| Stop at 1 of 16 items, sync, 5 stages | 86.19 ns / 0 B | 269.65 ns / 1,104 B | 733.42 ns / 3,496 B | 351.81 ns / 1,640 B | 288.06 ns / 1,104 B | 565.40 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 838.89 ns / <0.01 B | 1,651.38 ns / 1,582.49 B | 2,879.64 ns / 4,441.13 B | 1,845.67 ns / 2,117.69 B | 1,737.02 ns / 1,581.75 B | 2,413.07 ns / 2,323.31 B |
| Short-circuit at stage 1 of 3, warm | 1.55 ns / 0 B | 4.52 ns / 0 B | 88.04 ns / 552 B | 79.43 ns / 320 B | 28.74 ns / 0 B | 107.48 ns / 288 B |
| Async hooks, first success in scope | 666.34 ns / 792 B | 775.06 ns / 864 B | 1,425.54 ns / 1,616 B | 885.73 ns / 1,136 B | 871.09 ns / 920 B | 782.75 ns / 1,128 B |
| Async hooks, warm success | 21.94 ns / 0 B | 43.63 ns / 0 B | 166.40 ns / 768 B | 116.28 ns / 320 B | 59.85 ns / 0 B | 188.10 ns / 360 B |
| Async hooks, outer failure on first call | 5,831.22 ns / 2,032 B | 8,334.93 ns / 4,168.24 B | 7,221.68 ns / 3,712.19 B | 6,182.15 ns / 3,544.13 B | 6,253.78 ns / 3,328 B | 9,810.03 ns / 5,208.29 B |

### .NET 10.0.16

| Workload | Zendiator 2.0.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.35 ns / 0 B | 8.71 ns / 0 B | 40.57 ns / 200 B | 39.27 ns / 64 B | 29.68 ns / 0 B | 31.33 ns / 0 B |
| SendAsync, 5 stages | 4.41 ns / 0 B | 17.61 ns / 0 B | 140.88 ns / 1,016 B | 92.41 ns / 544 B | 37.01 ns / 0 B | 158.79 ns / 0 B |
| Resolve again and send, 0 stages | 25.85 ns / 0 B | 43.00 ns / 0 B | 61.53 ns / 200 B | 73.06 ns / 64 B | 54.44 ns / 0 B | 65.53 ns / 0 B |
| Resolve again and send, 5 stages | 36.43 ns / 0 B | 50.75 ns / 0 B | 164.17 ns / 1,016 B | 123.96 ns / 544 B | 61.88 ns / 0 B | 194.36 ns / 0 B |
| New scope, one send, dispose, 5 stages | 76.13 ns / 344 B | 131.90 ns / 568 B | 243.15 ns / 1,400 B | 188.17 ns / 920 B | 555.31 ns / 1,712 B | 339.68 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 147.52 ns / 0 B | — | 1,008.72 ns / 4,784 B | 201.63 ns / 0 B | 171.25 ns / 0 B | 763.86 ns / 0 B |
| Stream 1,024 items, sync, 5 stages | 12,508.21 ns / 0 B | 96,342.88 ns / 1,104 B | 190,204.46 ns / 3,592 B | 96,211.06 ns / 1,688 B | 102,458.69 ns / 1,104 B | 111,311.03 ns / 1,808 B |
| Stream 1,024 items, async, 5 stages | 223,023.18 ns / 7.01 B | 601,737.56 ns / 1,584 B | 980,682.99 ns / 4,552 B | 603,873.17 ns / 2,168 B | 598,397.77 ns / 1,584 B | 654,896.94 ns / 2,368 B |
| Stop at 1 of 16 items, sync, 5 stages | 96.12 ns / 0 B | 288.90 ns / 1,104 B | 801.41 ns / 3,592 B | 382.23 ns / 1,688 B | 315.43 ns / 1,104 B | 621.32 ns / 1,808 B |
| Stop at 1 of 16 items, async, 5 stages | 868.48 ns / <0.01 B | 1,575.52 ns / 1,583.22 B | 2,524.20 ns / 4,549.78 B | 1,764.81 ns / 2,167.04 B | 1,632.41 ns / 1,583.29 B | 2,069.56 ns / 2,366.94 B |
| Short-circuit at stage 1 of 3, warm | 2.08 ns / 0 B | 5.06 ns / 0 B | 95.93 ns / 584 B | 88.79 ns / 352 B | 30.10 ns / 0 B | 114.74 ns / 312 B |
| Async hooks, first success in scope | 714.61 ns / 792 B | 755.98 ns / 864 B | 1,421.37 ns / 1,648 B | 1,241.47 ns / 1,168 B | 923.47 ns / 920 B | 1,262.34 ns / 1,152 B |
| Async hooks, warm success | 25.37 ns / 0 B | 49.70 ns / 0 B | 177.18 ns / 800 B | 132.18 ns / 352 B | 69.88 ns / 0 B | 200.14 ns / 384 B |
| Async hooks, outer failure on first call | 6,793.94 ns / 2,584 B | 9,505.66 ns / 4,168.24 B | 7,504.55 ns / 3,744.14 B | 6,993.67 ns / 3,576.18 B | 7,134.67 ns / 3,328 B | 10,898.67 ns / 5,232.28 B |

## What each row measures

- **Requests.** The host builds the service provider before timing. `SendAsync` uses a resolved mediator and completes synchronously. The five-stage case runs five synchronous `Before` transformations. The resolution rows look up the mediator again within the same scope. The new-scope row includes creation, one send and disposal.
- **Notifications.** `PublishAsync` delivers to 16 subscribers whose operations complete synchronously.
- **Streams.** The consumer reads all 1,024 items or stops after one of 16. Both cases include disposal. Async producers execute `Task.Yield()` per item. Zendiator converts the iterator into a reusable cursor. Other adapters use their streaming APIs and compiler-generated iterators. All consumers use pooled `ValueTask` builders. A hand-written source checks the generated cursor's results.
- **Short-circuit.** The first of three stages returns a result. Validation checks that the handler never runs.
- **Async hooks.** Three scoped hooks and one scoped handler complete synchronously. The first call resolves the entry point in an existing scope. Each cold iteration uses 16,384 fresh scopes. Scope creation and disposal stay outside the hook timer. On failure the outer `Before` throws, the error and exit callbacks run, and the handler stays uncalled.

The [hook validation](HPeerComparison/HValidation.cs) checks call order and activation identities. On outer failure, Zendiator creates one receiver. MediatR and Foundatio create three each. The other libraries create four each. The [DispatchR adapter](HPeerComparison/HAdapters.cs) registers an alias that disposes the outer hook twice outside the timer. Other receivers receive one disposal call.

The memory diagnoser includes worker-thread activity. The .NET 10 full async stream includes one allocation interval of 9,512 bytes over 226 operations. Five other intervals reported zero. The [allocation analysis](../docs/benchmarks/2.0.0/report.md#how-to-interpret-zero-allocation) keeps all six observations and describes separate replays.

## Reproduce the comparison

Use Python 3.12 or later and a clean checkout of the [measured revision](https://github.com/Htkym/zendiator/commit/a5a86f0211db77f995681546ef5f4a0c1cbab2d5). Run from the repository root and choose unused output paths outside the checkout.

| Target runtime | SDK | Expected cases |
| --- | --- | ---: |
| .NET 11.0.1 | 11.0.101 | 498 |
| .NET 10.0.16 | 11.0.100 | 498 |

Select the corresponding `dotnet` host on `PATH` before each command. Check `dotnet --version` and `dotnet --list-runtimes`. Add `--dry-run` to preview the plan without starting a measurement.

```powershell
$driver = 'benchmarks/Zendiator.UseCaseBenchmarks/run_interleaved.py'
python $driver --paired --runtime 11.0.1 --affinity 0xF --output ../paired-11
python $driver --paired --runtime 10.0.16 --affinity 0xF --output ../paired-10
```

Choose an affinity mask for comparable cores on your host or omit `--affinity` for unrestricted scheduling. The driver checks the mask at process setup and exit. `--expect-sdk` overrides the SDK selection check. The runtime must match exactly.

The driver restores locked dependencies, builds one BenchmarkDotNet host per suite and validates the adapters. Each of the 83 available library/workload combinations runs six times. Each process uses 10 warmup iterations and 12 measurement iterations with a requested duration of 125 ms. Cold hook cases use fixed invocation counts.

Keep `paired.json`, the plan, process identities, binary hashes, validation traces and logs. To resume an interrupted run, use the original arguments with `--resume`. A separate per-case build profile omits `--paired` and `--affinity`. It uses one logical processor, 20 warmups and 12 iterations of 500 ms. Use a separate output path with `--reverse` for the opposite order.

## Measure suspending calls and allocations

Use .NET 10 and .NET 11 for the [V2 probes](Zendiator.V2Benchmarks/Program.cs). The `--allocations` run resumes each suspended operation on the same thread and verifies the checksum. The second invocation uses the thread pool and reports CSV. The probes also cover 151 routes, validation unions and disabled telemetry.

```powershell
$project = 'benchmarks/Zendiator.V2Benchmarks'
dotnet build $project -c Release
foreach ($framework in 'net10.0', 'net11.0') {
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll" --allocations
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll"
}
```

[Allocation checks](Zendiator.V2Benchmarks/AllocationChecks.cs) · [Measured counts](../docs/benchmarks/2.0.0/allocations.csv) · [Timing observations](../docs/benchmarks/2.0.0/probes.csv)

## Compare union dispatch

The [union suite](UnionComparison/UnionBenchmarks.cs) is separate from the 14 workloads. Run from `benchmarks/UnionComparison` with the .NET 11 SDK and the exact 11.0.0 runtime.

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

The default uses project references. To measure a package, set `ZENDIATOR_BENCH_PACKAGE_VERSION` to the exact version and `ZENDIATOR_BENCH_PACKAGE_FEED` to a NuGet directory or HTTPS v3 service index. The build downloads the packages and checks their SHA-256 hashes against the restored archives.

## Archived results

[1.1.0 comparison](../docs/benchmarks/1.1.0/comparison.json) · [1.0.1 summary](results/f2973af-representative-summary.csv) · [1.0.0 allocation control](results/8140637-allocation-baseline.csv) · [1.0.0 prerelease](results/0d53c53-representative-summary.csv)
