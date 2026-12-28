# Zendiator benchmarks

[日本語](README.ja.md) · [.NET 10 results](../docs/benchmarks/2.1.0/report-net10.md) · [Raw data](../docs/benchmarks/2.1.0/measurements-net10.json) · [.NET 11 results](../docs/benchmarks/2.1.0/report.md) · [Raw data](../docs/benchmarks/2.1.0/measurements.json)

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

The main 2.1.0 results used `High` for both versions on a busy Windows host. The script above uses the default priority. To reproduce the launch settings, copy `Run.ps1` outside the checkout, pass `-CandidateRoot .` and use `./benchmarks/Zendiator.V21Benchmarks/Zendiator.V21Benchmarks.csproj` as the project path in `dotnet build`. Replace the `$json = dotnet …` line and its exit check in the copy with the block below. For the union probe, use the same launch settings with the candidate DLL and `--generated-unions` in eight separate processes. The six-library comparison below uses its own BenchmarkDotNet driver.

```powershell
$log = "$out/$pair-$name.out"
$parameters = '"{0}" {1}' -f $builds[$name].Binary, ($arguments -join ' ')
$process = Start-Process -FilePath dotnet -ArgumentList $parameters -WindowStyle Hidden `
    -PassThru -RedirectStandardOutput $log -RedirectStandardError "$out/$pair-$name.err"
try {
    $process.PriorityClass = 'High'
    if ($process.PriorityClass -ne 'High') { throw 'Priority was not set.' }
    $process.WaitForExit()
    if ($process.ExitCode) { throw "Pair $pair failed for $name." }
    $json = Get-Content -Raw -LiteralPath $log
} finally {
    $process.Dispose()
}
```

## Zendiator 2.1.0 mediator benchmarks for .NET 10 and .NET 11

[日本語](README.ja.md) · [2.1.0 targets](../docs/benchmarks/2.1.0/report.md) · [Six observations per case and build hashes](../docs/benchmarks/2.1.0/comparison.json) · [Workload matrix](representative.json)

Zendiator 2.1.0 had the lowest mean time and the smallest managed allocation in all 14 workloads on both runtimes. It tied on allocation in 7 workloads on .NET 11 and 7 on .NET 10. These results describe the tested adapters, hardware and workload sizes. Small timing differences can fall within run-to-run variation.

## Results by workload

Each cell shows mean time and managed bytes allocated per operation. A positive allocation below 0.01 B/op appears as `<0.01 B`. The dash marks the missing notification equivalent in Immediate.Handlers. A dagger (†) marks each library tied for the smallest allocation before rounding.

BenchmarkDotNet 0.15.8, Windows 11 x64, Intel Core Ultra 7 258V, Release, default JIT and workstation GC. All libraries ran on logical CPUs 0–3, the four performance cores of this machine. Six fresh processes per case alternated the library order.

### .NET 11.0.1

| Workload | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.36 ns / 0 B† | 10.36 ns / 0 B† | 44.99 ns / 192 B | 54.62 ns / 56 B | 37.97 ns / 0 B† | 35.62 ns / 0 B† |
| SendAsync, 5 stages | 5.69 ns / 0 B† | 19.63 ns / 0 B† | 172.44 ns / 968 B | 111.41 ns / 496 B | 43.21 ns / 0 B† | 180.18 ns / 0 B† |
| Resolve again and send, 0 stages | 31.33 ns / 0 B† | 42.81 ns / 0 B† | 72.58 ns / 192 B | 87.54 ns / 56 B | 64.77 ns / 0 B† | 68.26 ns / 0 B† |
| Resolve again and send, 5 stages | 33.83 ns / 0 B† | 49.79 ns / 0 B† | 200.79 ns / 968 B | 134.07 ns / 496 B | 72.68 ns / 0 B† | 214.25 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 89.59 ns / 344 B | 152.53 ns / 568 B | 283.86 ns / 1,352 B | 234.89 ns / 872 B | 594.29 ns / 1,712 B | 488.81 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 173.53 ns / 0 B† | — | 1,110.20 ns / 4,392 B | 248.59 ns / 0 B† | 223.77 ns / 0 B† | 838.73 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 28,539.49 ns / 0 B | 107,362.56 ns / 1,104 B | 215,704.55 ns / 3,496 B | 106,393.65 ns / 1,640 B | 103,153.34 ns / 1,104 B | 121,634.46 ns / 1,768 B |
| Stream 1,024 items, async, 5 stages | 196,487.17 ns / 0 B | 495,036.38 ns / 1,584 B | 791,215.54 ns / 4,456 B | 509,513.70 ns / 2,120 B | 485,066.70 ns / 1,584 B | 539,332.80 ns / 2,328 B |
| Stop at 1 of 16 items, sync, 5 stages | 118.17 ns / 0 B | 343.13 ns / 1,104 B | 887.49 ns / 3,496 B | 431.31 ns / 1,640 B | 357.72 ns / 1,104 B | 691.22 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 2,007.58 ns / <0.01 B | 4,609.61 ns / 1,583.35 B | 7,207.80 ns / 4,452.52 B | 4,760.79 ns / 2,119.24 B | 4,140.28 ns / 1,583.39 B | 6,265.85 ns / 2,326.95 B |
| Short-circuit at stage 1 of 3, warm | 2.08 ns / 0 B† | 5.71 ns / 0 B† | 107.29 ns / 552 B | 98.23 ns / 320 B | 36.33 ns / 0 B† | 133.13 ns / 288 B |
| Async hooks, first success in scope | 878.47 ns / 792 B | 931.27 ns / 864 B | 1,867.95 ns / 1,616 B | 1,058.41 ns / 1,136 B | 1,022.42 ns / 920 B | 925.08 ns / 1,128 B |
| Async hooks, warm success | 27.97 ns / 0 B† | 55.30 ns / 0 B† | 209.28 ns / 768 B | 151.40 ns / 320 B | 78.78 ns / 0 B† | 229.73 ns / 360 B |
| Async hooks, outer failure on first call | 5,237.74 ns / 1,656 B | 10,479.06 ns / 4,168.10 B | 8,557.44 ns / 3,712.20 B | 7,598.02 ns / 3,544.13 B | 7,962.07 ns / 3,328 B | 12,880.81 ns / 5,208.22 B |

### .NET 10.0.16

| Workload | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.79 ns / 0 B† | 10.53 ns / 0 B† | 53.38 ns / 200 B | 49.93 ns / 64 B | 33.61 ns / 0 B† | 36.23 ns / 0 B† |
| SendAsync, 5 stages | 5.13 ns / 0 B† | 21.24 ns / 0 B† | 164.30 ns / 1,016 B | 103.42 ns / 544 B | 48.75 ns / 0 B† | 216.81 ns / 0 B† |
| Resolve again and send, 0 stages | 30.32 ns / 0 B† | 47.65 ns / 0 B† | 75.92 ns / 200 B | 96.91 ns / 64 B | 66.17 ns / 0 B† | 75.28 ns / 0 B† |
| Resolve again and send, 5 stages | 41.83 ns / 0 B† | 57.86 ns / 0 B† | 207.12 ns / 1,016 B | 142.27 ns / 544 B | 73.33 ns / 0 B† | 218.12 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 86.30 ns / 344 B | 147.51 ns / 568 B | 250.08 ns / 1,400 B | 204.40 ns / 920 B | 627.56 ns / 1,712 B | 384.78 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 180.19 ns / 0 B† | — | 1,146.39 ns / 4,784 B | 240.21 ns / 0 B† | 201.25 ns / 0 B† | 3,073.01 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 29,383.46 ns / 0 B | 118,850.69 ns / 1,104 B | 208,922.17 ns / 3,592 B | 105,822.76 ns / 1,688 B | 107,883.94 ns / 1,104 B | 126,825.39 ns / 1,808 B |
| Stream 1,024 items, async, 5 stages | 147,520.90 ns / 0 B | 481,810.08 ns / 1,584 B | 834,398.20 ns / 4,552 B | 523,167.07 ns / 2,168 B | 599,379.34 ns / 1,584 B | 537,400.43 ns / 2,378.67 B |
| Stop at 1 of 16 items, sync, 5 stages | 115.66 ns / 0 B | 328.61 ns / 1,104 B | 907.08 ns / 3,592 B | 465.95 ns / 1,688 B | 364.49 ns / 1,104 B | 703.27 ns / 1,808 B |
| Stop at 1 of 16 items, async, 5 stages | 1,383.01 ns / <0.01 B | 2,897.60 ns / 1,583.00 B | 4,770.92 ns / 4,542.27 B | 3,577.60 ns / 2,164.55 B | 2,595.84 ns / 1,582.34 B | 3,836.58 ns / 2,364.15 B |
| Short-circuit at stage 1 of 3, warm | 2.44 ns / 0 B† | 6.21 ns / 0 B† | 114.41 ns / 584 B | 95.96 ns / 352 B | 35.20 ns / 0 B† | 135.62 ns / 312 B |
| Async hooks, first success in scope | 822.86 ns / 792 B | 928.62 ns / 864 B | 1,978.65 ns / 1,648 B | 1,634.15 ns / 1,168 B | 1,148.23 ns / 920 B | 1,680.13 ns / 1,152 B |
| Async hooks, warm success | 27.40 ns / 0 B† | 63.91 ns / 0 B† | 219.76 ns / 800 B | 154.98 ns / 352 B | 91.20 ns / 0 B† | 259.31 ns / 384 B |
| Async hooks, outer failure on first call | 6,221.84 ns / 1,656 B | 11,726.39 ns / 4,168.20 B | 12,651.39 ns / 3,744.29 B | 8,186.59 ns / 3,576.21 B | 8,338.17 ns / 3,328 B | 13,482.79 ns / 5,232.28 B |

## What each row measures

- **Requests.** The host builds the service provider before timing. `SendAsync` uses a resolved mediator and completes synchronously. The five-stage case runs five synchronous `Before` transformations. The resolution rows look up the mediator again within the same scope. The new-scope row includes creation, one send and disposal.
- **Notifications.** `PublishAsync` delivers to 16 subscribers whose operations complete synchronously.
- **Streams.** The consumer reads all 1,024 items or stops after one of 16. Both cases include disposal. Async producers execute `Task.Yield()` per item. Zendiator converts the iterator into a reusable cursor. Other adapters use their streaming APIs and compiler-generated iterators. All consumers use pooled `ValueTask` builders. A hand-written source checks the generated cursor's results.
- **Short-circuit.** The first of three stages returns a result. Validation checks that the handler never runs.
- **Async hooks.** Three scoped hooks and one scoped handler complete synchronously. The first call resolves the entry point in an existing scope. Each cold iteration uses 16,384 fresh scopes. Scope creation and disposal stay outside the hook timer. On failure the outer `Before` throws, the error and exit callbacks run, and the handler stays uncalled.

The [hook validation](HPeerComparison/HValidation.cs) checks call order and activation identities. On outer failure, Zendiator creates one receiver. MediatR and Foundatio create three each. The other libraries create four each. The [DispatchR adapter](HPeerComparison/HAdapters.cs) registers an alias that disposes the outer hook twice outside the timer. Other receivers receive one disposal call.

The memory diagnoser includes worker-thread activity. The [measurement file](../docs/benchmarks/2.1.0/comparison.json) lists total bytes and operation counts for every process, time and allocation means, and the libraries that tied.

## Reproduce the comparison

Use Python 3.12 or later and a clean checkout of the `v2.1.0` tag. The measurement files identify the pre-release source commit `61ef8b6f4f7b96a278ed2f7eeef7b62a0005b6ab`. Run from the repository root and choose unused output paths outside the checkout.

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

Each case warms up with 10,000 calls, then measures another 10,000 calls through the same loop. Both checksums must match the expected value. Any managed allocation on the measuring thread during the second batch fails the check.

```powershell
$project = 'benchmarks/Zendiator.V2Benchmarks'
dotnet build $project -c Release
foreach ($framework in 'net10.0', 'net11.0') {
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll" --allocations
    dotnet "$project/bin/Release/$framework/Zendiator.V2Benchmarks.dll"
}
```

[Allocation checks](Zendiator.V2Benchmarks/AllocationChecks.cs) · [2.0.0 Measured counts](../docs/benchmarks/2.0.0/allocations.csv) · [2.0.0 Timing observations](../docs/benchmarks/2.0.0/probes.csv)

## Compare union dispatch

The [union suite](UnionComparison/UnionBenchmarks.cs) is separate from the 14 workloads. Run from `benchmarks/UnionComparison` with the .NET 11 SDK and the exact 11.0.0 runtime.

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

The default uses project references. To measure a package, set `ZENDIATOR_BENCH_PACKAGE_VERSION` to the exact version and `ZENDIATOR_BENCH_PACKAGE_FEED` to a NuGet directory or HTTPS v3 service index. The build downloads the packages and checks their SHA-256 hashes against the restored archives.

## Archived results

[2.0.0 comparison](../docs/benchmarks/2.0.0/report.md) · [1.1.0 comparison](../docs/benchmarks/1.1.0/comparison.json) · [1.0.1 summary](results/f2973af-representative-summary.csv) · [1.0.0 allocation control](results/8140637-allocation-baseline.csv) · [1.0.0 prerelease](results/0d53c53-representative-summary.csv)
