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
| SendAsync, no middleware | 1.93 ns / 0 B† | 13.63 ns / 0 B† | 60.85 ns / 192 B | 60.62 ns / 56 B | 48.78 ns / 0 B† | 49.51 ns / 0 B† |
| SendAsync, 5 stages | 4.64 ns / 0 B† | 26.51 ns / 0 B† | 214.77 ns / 968 B | 128.49 ns / 496 B | 67.29 ns / 0 B† | 244.53 ns / 0 B† |
| Resolve again and send, 0 stages | 41.77 ns / 0 B† | 61.41 ns / 0 B† | 93.11 ns / 192 B | 112.56 ns / 56 B | 91.92 ns / 0 B† | 91.89 ns / 0 B† |
| Resolve again and send, 5 stages | 48.07 ns / 0 B† | 70.26 ns / 0 B† | 263.32 ns / 968 B | 171.05 ns / 496 B | 99.87 ns / 0 B† | 312.26 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 111.97 ns / 344 B | 181.20 ns / 568 B | 366.10 ns / 1,352 B | 274.89 ns / 872 B | 869.36 ns / 1,712 B | 600.41 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 231.81 ns / 0 B† | — | 1,315.27 ns / 4,392 B | 354.02 ns / <0.01 B | 300.03 ns / 0 B† | 1,003.17 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 36,675.96 ns / 0 B | 136,983.60 ns / 1,104 B | 265,611.37 ns / 3,496 B | 129,930.09 ns / 1,640 B | 136,294.90 ns / 1,104 B | 149,375.86 ns / 1,777.33 B |
| Stream 1,024 items, async, 5 stages | 208,244.58 ns / 0.02 B | 631,870.41 ns / 1,584 B | 1,020,288.95 ns / 4,456 B | 592,047.73 ns / 2,120 B | 706,405.41 ns / 1,584 B | 790,063.22 ns / 2,356 B |
| Stop at 1 of 16 items, sync, 5 stages | 137.89 ns / 0 B | 410.96 ns / 1,104 B | 1,003.14 ns / 3,496 B | 480.50 ns / 1,640 B | 426.94 ns / 1,104 B | 798.77 ns / 1,768 B |
| Stop at 1 of 16 items, async, 5 stages | 8,464.61 ns / <0.01 B | 28,959.63 ns / 1,583.33 B | 49,486.77 ns / 4,453.13 B | 37,571.51 ns / 2,119.38 B | 20,342.73 ns / 1,583.46 B | 48,978.72 ns / 2,327.04 B |
| Short-circuit at stage 1 of 3, warm | 3.06 ns / 0 B† | 7.58 ns / 0 B† | 145.05 ns / 552 B | 129.29 ns / 320 B | 53.56 ns / 0 B† | 156.31 ns / 288 B |
| Async hooks, first success in scope | 1,015.59 ns / 792 B | 1,050.29 ns / 864.00 B | 3,579.97 ns / 1,616 B | 1,561.24 ns / 1,136 B | 1,294.58 ns / 920 B | 1,094.23 ns / 1,128 B |
| Async hooks, warm success | 35.40 ns / 0 B† | 67.92 ns / 0 B† | 275.93 ns / 768 B | 170.07 ns / 320 B | 101.87 ns / 0 B† | 282.85 ns / 360 B |
| Async hooks, outer failure on first call | 6,410.83 ns / 1,656 B | 12,983.91 ns / 4,168.29 B | 10,251.57 ns / 3,712.10 B | 9,231.90 ns / 3,544.12 B | 9,092.22 ns / 3,328 B | 14,415.93 ns / 5,208.18 B |

### .NET 10.0.16

| Workload | Zendiator 2.1.0 | Immediate.Handlers 4.4.0 | MediatR 15.0.0 | Mediator 3.0.2 | DispatchR.Mediator 2.3.1 | Foundatio.Mediator 1.3.3 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| SendAsync, no middleware | 1.71 ns / 0 B† | 11.88 ns / 0 B† | 71.66 ns / 200 B | 68.86 ns / 64 B | 42.11 ns / 0 B† | 48.37 ns / 0 B† |
| SendAsync, 5 stages | 4.95 ns / 0 B† | 21.35 ns / 0 B† | 184.96 ns / 1,016 B | 116.68 ns / 544 B | 45.95 ns / 0 B† | 183.76 ns / 0 B† |
| Resolve again and send, 0 stages | 32.76 ns / 0 B† | 46.30 ns / 0 B† | 72.44 ns / 200 B | 88.26 ns / 64 B | 62.32 ns / 0 B† | 75.76 ns / 0 B† |
| Resolve again and send, 5 stages | 48.61 ns / 0 B† | 57.12 ns / 0 B† | 205.54 ns / 1,016 B | 154.89 ns / 544 B | 73.28 ns / 0 B† | 227.57 ns / 0 B† |
| New scope, one send, dispose, 5 stages | 93.16 ns / 344 B | 181.46 ns / 568 B | 285.55 ns / 1,400 B | 216.77 ns / 920 B | 759.84 ns / 1,712 B | 398.94 ns / 856 B |
| PublishAsync, 16 subscribers, sync completion | 170.82 ns / 0 B† | — | 1,179.87 ns / 4,784 B | 231.37 ns / 0 B† | 202.08 ns / 0 B† | 840.36 ns / 0 B† |
| Stream 1,024 items, sync, 5 stages | 28,611.46 ns / 0 B | 104,942.36 ns / 1,104 B | 216,032.78 ns / 3,592 B | 107,587.29 ns / 1,688 B | 111,343.47 ns / 1,104 B | 126,000.19 ns / 1,808 B |
| Stream 1,024 items, async, 5 stages | 133,491.98 ns / 0 B | 440,144.67 ns / 1,584 B | 749,861.20 ns / 4,552 B | 452,884.33 ns / 2,168 B | 432,410.15 ns / 1,584 B | 531,540.61 ns / 2,378.67 B |
| Stop at 1 of 16 items, sync, 5 stages | 121.48 ns / 0 B | 335.05 ns / 1,104 B | 920.79 ns / 3,592 B | 458.27 ns / 1,688 B | 367.75 ns / 1,104 B | 735.21 ns / 1,808 B |
| Stop at 1 of 16 items, async, 5 stages | 2,054.85 ns / <0.01 B | 3,713.16 ns / 1,582.42 B | 5,589.46 ns / 4,542.84 B | 3,395.05 ns / 2,161.74 B | 3,332.35 ns / 1,581.49 B | 4,226.12 ns / 2,364.18 B |
| Short-circuit at stage 1 of 3, warm | 2.38 ns / 0 B† | 6.25 ns / 0 B† | 112.35 ns / 584 B | 102.52 ns / 352 B | 35.69 ns / 0 B† | 130.24 ns / 312 B |
| Async hooks, first success in scope | 819.03 ns / 792 B | 912.11 ns / 864 B | 1,761.98 ns / 1,648 B | 1,512.16 ns / 1,168 B | 1,144.58 ns / 920 B | 1,453.93 ns / 1,152 B |
| Async hooks, warm success | 30.54 ns / 0 B† | 59.11 ns / 0 B† | 218.14 ns / 800 B | 159.99 ns / 352 B | 79.36 ns / 0 B† | 237.55 ns / 384 B |
| Async hooks, outer failure on first call | 6,195.65 ns / 1,656 B | 11,355.01 ns / 4,168.11 B | 8,844.72 ns / 3,744.16 B | 8,695.43 ns / 3,576.16 B | 8,601.24 ns / 3,328 B | 13,098.97 ns / 5,232.22 B |

## What each row measures

- **Requests.** The host builds the service provider before timing. `SendAsync` uses a resolved mediator and completes synchronously. The five-stage case runs five synchronous `Before` transformations. The resolution rows look up the mediator again within the same scope. The new-scope row includes creation, one send and disposal.
- **Notifications.** `PublishAsync` delivers to 16 subscribers whose operations complete synchronously.
- **Streams.** The consumer reads all 1,024 items or stops after one of 16. Both cases include disposal. Async producers execute `Task.Yield()` per item. Zendiator converts the iterator into a reusable cursor. Other adapters use their streaming APIs and compiler-generated iterators. All consumers use pooled `ValueTask` builders. A hand-written source checks the generated cursor's results.
- **Short-circuit.** The first of three stages returns a result. Validation checks that the handler never runs.
- **Async hooks.** Three scoped hooks and one scoped handler complete synchronously. The first call resolves the entry point in an existing scope. Each cold iteration uses 16,384 fresh scopes. Scope creation and disposal stay outside the hook timer. On failure the outer `Before` throws, the error and exit callbacks run, and the handler stays uncalled.

The [hook validation](HPeerComparison/HValidation.cs) checks call order and activation identities. On outer failure, Zendiator creates one receiver. MediatR and Foundatio create three each. The other libraries create four each. The [DispatchR adapter](HPeerComparison/HAdapters.cs) registers an alias that disposes the outer hook twice outside the timer. Other receivers receive one disposal call.

The memory diagnoser includes worker-thread activity. The [measurement file](../docs/benchmarks/2.1.0/comparison.json) lists total bytes and operation counts for every process, time and allocation means, and the libraries that tied.

## Reproduce the comparison

Use Python 3.12 or later and a clean checkout of measured commit `a2d896c20c1e2538ce0c8bbd7c34f87ec0ef3d00`. Run from the repository root and choose unused output paths outside the checkout.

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

[Allocation checks](Zendiator.V2Benchmarks/AllocationChecks.cs) · [2.0.0 Measured counts](../docs/benchmarks/2.0.0/allocations.csv) · [2.0.0 Timing observations](../docs/benchmarks/2.0.0/probes.csv)

## Compare union dispatch

The [union suite](UnionComparison/UnionBenchmarks.cs) is separate from the 14 workloads. Run from `benchmarks/UnionComparison` with the .NET 11 SDK and the exact 11.0.0 runtime.

```powershell
dotnet run -c Release -- --filter '*' --artifacts ../../../zendiator-union --exporters json
```

The default uses project references. To measure a package, set `ZENDIATOR_BENCH_PACKAGE_VERSION` to the exact version and `ZENDIATOR_BENCH_PACKAGE_FEED` to a NuGet directory or HTTPS v3 service index. The build downloads the packages and checks their SHA-256 hashes against the restored archives.

## Archived results

[2.0.0 comparison](../docs/benchmarks/2.0.0/report.md) · [1.1.0 comparison](../docs/benchmarks/1.1.0/comparison.json) · [1.0.1 summary](results/f2973af-representative-summary.csv) · [1.0.0 allocation control](results/8140637-allocation-baseline.csv) · [1.0.0 prerelease](results/0d53c53-representative-summary.csv)
