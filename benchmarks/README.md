# Zendiator benchmarks

[日本語](README.ja.md) · [2.2.0 comparison](../docs/benchmarks/2.2.0/comparison.json) · [Direct calls and iterators](../docs/benchmarks/2.2.0/direct.md)

## Compare 2.1.0 with 2.0.0

[.NET 10 results](../docs/benchmarks/2.1.0/report-net10.md) · [Raw data](../docs/benchmarks/2.1.0/measurements-net10.json) · [.NET 11 results](../docs/benchmarks/2.1.0/report.md) · [Raw data](../docs/benchmarks/2.1.0/measurements.json)

Use Windows x64, .NET SDK 11.0.100 and runtimes 10.0.16 and 11.0.0. Check the same limits separately on each runtime. Record any competing CPU load. Run from the root of a clean `v2.1.0` checkout. The command below creates a separate `v2.0.0` worktree for the baseline. Choose a new output directory.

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

## Zendiator 2.2.0 mediator benchmarks for .NET 10 and .NET 11

[日本語](README.ja.md) · [2.1.0 results](../docs/benchmarks/2.1.0/report.md) · [Six observations per case and build hashes](../docs/benchmarks/2.2.0/comparison.json) · [Workload matrix](representative.json)

Zendiator 2.2.0 had the lowest mean time and smallest managed allocation in all 14 workloads on both runtimes. Seven workloads tied on allocation on each runtime. Other work was running on the host. Small timing differences can fall within run-to-run variation.

## Results by workload

Each cell shows mean time and managed bytes allocated per operation. A positive allocation below 0.01 B/op appears as `<0.01 B`. The dash marks the missing notification equivalent in Immediate.Handlers. A dagger (†) marks each library tied for the smallest allocation before rounding.

BenchmarkDotNet 0.15.8, Windows 11 x64, Intel Core Ultra 7 258V, Release, default JIT and workstation GC. All libraries ran on logical CPUs 0–3, the four performance cores of this machine. Six fresh processes per case alternated the library order.

### .NET 11.0.1

| Workload | Zendiator 2.2.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.02 ns / 0 B† | 9.59 ns / 0 B† | 44.09 ns / 192 B | 46.35 ns / 56 B | 34.20 ns / 0 B† | 33.92 ns / 0 B† |
| SendAsync, 5 stages | 3.92 ns / 0 B† | 16.91 ns / 0 B† | 166.26 ns / 968 B | 99.26 ns / 496 B | 40.71 ns / 0 B† | 173.83 ns / 0 B† |
| Resolve again and send, 0 stages | 28.81 ns / 0 B† | 40.31 ns / 0 B† | 76.01 ns / 192 B | 79.00 ns / 56 B | 62.83 ns / 0 B† | 74.82 ns / 0 B† |
| Resolve again and send, 5 stages | 34.97 ns / 0 B† | 49.81 ns / 0 B† | 227.80 ns / 968 B | 148.92 ns / 496 B | 76.23 ns / 0 B† | 250.83 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 123.58 ns / 344 B | 166.08 ns / 568 B | 365.93 ns / 1,352 B | 258.87 ns / 872 B | 746.81 ns / 1,712 B | 627.50 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 186.60 ns / 0 B† | — | 1,114.61 ns / 4,392 B | 285.43 ns / 0 B† | 251.40 ns / 0 B† | 922.69 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 31,935.04 ns / 0 B | 113,862.93 ns / 1,104 B | 234,686.89 ns / 3,496 B | 119,142.20 ns / 1,640 B | 125,101.82 ns / 1,104 B | 131,144.05 ns / 1,768 B |
| Stream 1,024 items, async, 5 stages | 481,391.85 ns / 1.71 B | 829,162.13 ns / 1,584 B | 1,364,223.72 ns / 4,456 B | 892,390.52 ns / 2,120 B | 1,057,772.12 ns / 1,584 B | 836,226.39 ns / 2,337.33 B |
| Stop at 1 of 16 items, sync, 5 stages | 131.58 ns / 0 B | 432.90 ns / 1,104 B | 940.58 ns / 3,496 B | 498.78 ns / 1,640 B | 380.46 ns / 1,104 B | 748.64 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 2,002.35 ns / <0.01 B | 2,912.28 ns / 1,583.02 B | 10,875.92 ns / 4,447.25 B | 7,889.57 ns / 2,118.24 B | 3,084.31 ns / 1,583.07 B | 3,852.83 ns / 2,325.25 B |
| Short-circuit at stage 1 of 3, warm | 2.31 ns / 0 B† | 6.73 ns / 0 B† | 119.77 ns / 552 B | 106.99 ns / 320 B | 35.95 ns / 0 B† | 172.57 ns / 288 B |
| Async hooks, first success in scope | 868.61 ns / 792 B | 925.42 ns / 864 B | 1,801.52 ns / 1,616 B | 1,131.05 ns / 1,136 B | 1,051.38 ns / 920 B | 1,044.27 ns / 1,128 B |
| Async hooks, warm success | 26.37 ns / 0 B† | 52.17 ns / 0 B† | 229.75 ns / 768 B | 163.26 ns / 320 B | 85.15 ns / 0 B† | 253.72 ns / 360 B |
| Async hooks, outer failure on first call | 5,683.44 ns / 1,656 B | 10,879.90 ns / 4,168.30 B | 8,772.54 ns / 3,712.28 B | 7,822.47 ns / 3,544.21 B | 8,433.53 ns / 3,328 B | 12,165.82 ns / 5,208.32 B |

### .NET 10.0.16

| Workload | Zendiator 2.2.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.40 ns / 0 B† | 9.01 ns / 0 B† | 41.04 ns / 200 B | 41.60 ns / 64 B | 30.00 ns / 0 B† | 31.33 ns / 0 B† |
| SendAsync, 5 stages | 4.59 ns / 0 B† | 17.46 ns / 0 B† | 144.88 ns / 1,016 B | 93.15 ns / 544 B | 43.53 ns / 0 B† | 163.66 ns / 0 B† |
| Resolve again and send, 0 stages | 28.18 ns / 0 B† | 40.22 ns / 0 B† | 64.95 ns / 200 B | 75.28 ns / 64 B | 57.26 ns / 0 B† | 73.30 ns / 0 B† |
| Resolve again and send, 5 stages | 37.18 ns / 0 B† | 51.34 ns / 0 B† | 178.70 ns / 1,016 B | 128.71 ns / 544 B | 65.86 ns / 0 B† | 201.11 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 79.94 ns / 344 B | 138.03 ns / 568 B | 232.30 ns / 1,400 B | 185.99 ns / 920 B | 619.62 ns / 1,712 B | 328.53 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 150.63 ns / 0 B† | — | 1,007.71 ns / 4,784 B | 215.69 ns / 0 B† | 176.42 ns / 0 B† | 781.38 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 27,222.64 ns / 0 B | 98,172.79 ns / 1,104 B | 197,288.32 ns / 3,592 B | 99,053.57 ns / 1,688 B | 100,834.31 ns / 1,104 B | 121,024.79 ns / 1,808 B |
| Stream 1,024 items, async, 5 stages | 187,034.96 ns / 0 B | 613,641.26 ns / 1,584 B | 1,082,049.64 ns / 4,552 B | 619,302.48 ns / 2,168 B | 614,634.40 ns / 1,584 B | 677,810.63 ns / 2,368 B |
| Stop at 1 of 16 items, sync, 5 stages | 130.12 ns / 0 B | 409.78 ns / 1,104 B | 934.90 ns / 3,592 B | 404.28 ns / 1,688 B | 412.20 ns / 1,104 B | 811.23 ns / 1,808 B |
| Stop at 1 of 16 items, async, 5 stages | 1,133.60 ns / <0.01 B | 2,523.60 ns / 1,582.67 B | 4,439.86 ns / 4,542.84 B | 2,112.80 ns / 2,166.52 B | 2,908.62 ns / 1,582.45 B | 4,148.59 ns / 2,365.42 B |
| Short-circuit at stage 1 of 3, warm | 3.05 ns / 0 B† | 6.98 ns / 0 B† | 100.52 ns / 584 B | 93.61 ns / 352 B | 31.21 ns / 0 B† | 119.05 ns / 312 B |
| Async hooks, first success in scope | 703.10 ns / 792 B | 805.80 ns / 864 B | 1,679.59 ns / 1,648 B | 1,292.23 ns / 1,168 B | 934.82 ns / 920 B | 1,270.80 ns / 1,152 B |
| Async hooks, warm success | 24.38 ns / 0 B† | 52.49 ns / 0 B† | 233.59 ns / 800 B | 140.55 ns / 352 B | 72.79 ns / 0 B† | 210.55 ns / 384 B |
| Async hooks, outer failure on first call | 5,367.25 ns / 1,656 B | 10,256.14 ns / 4,168.28 B | 8,982.05 ns / 3,744.19 B | 8,336.52 ns / 3,576.30 B | 7,867.03 ns / 3,328 B | 11,785.24 ns / 5,232.27 B |

## What each row measures

- **Requests.** The host builds the service provider before timing. `SendAsync` uses a resolved mediator and completes synchronously. The five-stage case runs five synchronous `Before` transformations. The resolution rows look up the mediator again within the same scope. The new-scope row includes creation, one send and disposal.
- **Notifications.** `PublishAsync` delivers to 16 subscribers whose operations complete synchronously.
- **Streams.** The consumer reads all 1,024 items or stops after one of 16. Both cases include disposal. Async producers execute `Task.Yield()` per item. Zendiator converts the iterator into a reusable cursor. Other adapters use their streaming APIs and compiler-generated iterators. All consumers use pooled `ValueTask` builders. A hand-written source checks the generated cursor's results.
- **Short-circuit.** The first of three stages returns a result. Validation checks that the handler never runs.
- **Async hooks.** Three scoped hooks and one scoped handler complete synchronously. The first call resolves the entry point in an existing scope. Each cold iteration uses 16,384 fresh scopes. Scope creation and disposal stay outside the hook timer. On failure the outer `Before` throws, the error and exit callbacks run, and the handler stays uncalled.

The [hook validation](HPeerComparison/HValidation.cs) checks call order and activation identities. On outer failure, Zendiator creates one receiver. MediatR and Foundatio create three each. The other libraries create four each. The [DispatchR adapter](HPeerComparison/HAdapters.cs) registers an alias that disposes the outer hook twice outside the timer. Other receivers receive one disposal call.

The memory diagnoser includes worker-thread activity. The [measurement file](../docs/benchmarks/2.2.0/comparison.json) lists total bytes and operation counts for every process, time and allocation means, and the libraries that tied.

For the full asynchronous stream on .NET 11, Zendiator's per-process means ranged from 266 µs to 1.32 ms. One process recorded 2,328 bytes over 227 operations. The other five recorded zero. Averaging the six per-operation figures gives the reported 1.71 B.

## Reproduce the comparison

Use Python 3.12 or later and a clean checkout of the `v2.2.0` tag. The measurement files identify the pre-release source commit `2af14e28343f52e3968f0e37ab999e265702e8c5`. Run from the repository root and choose unused output paths outside the checkout.

| Target runtime | SDK | Expected cases |
| --- | --- | ---: |
| .NET 11.0.1 | 11.0.100 | 498 |
| .NET 10.0.16 | 11.0.100 | 498 |

Select the corresponding `dotnet` host on `PATH` before each command. Check `dotnet --version` and `dotnet --list-runtimes`. Add `--dry-run` to preview the plan without starting a measurement.

```powershell
$driver = 'benchmarks/Zendiator.UseCaseBenchmarks/run_interleaved.py'
python $driver --paired --runtime 11.0.1 --expect-sdk 11.0.100 --affinity 0xF --output ../paired-11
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
