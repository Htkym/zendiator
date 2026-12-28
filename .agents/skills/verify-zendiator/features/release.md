# Zendiator 2.1 release checks

Keep the [eight consumer cases](README.md) and [package checks](packages.md). The commands below use the optional personal harness at `$HOME/.agents/scripts/agent_run.py`. Start in the checkout containing this skill in PowerShell 7. Set `$candidate` to the clean checkout of the exact commit under test. For an older tag such as v2.1.0, use a separate worktree at that tag. Keep a separate run ID for each commit and retain earlier attempts.

```powershell
$tool = "$HOME/.agents/scripts/agent_run.py"
$id = 'release-21'
$sha = git -C $candidate rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the candidate commit' }
$checks = './.agents/skills/verify-zendiator/scripts/release_checks.py'
$state = python -I -B $tool init $id --repo $candidate --require perf.net10 --require perf.net11 --require unions.net10 --require unions.net11 --require peers --require public | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or !$state.root) { throw 'Cannot initialize the release run' }
$runRoot = $state.root
```

## Performance

Use the [benchmark protocol](../../../../benchmarks/README.md). Compare a clean v2.0.0 baseline with the identified candidate. Freeze machine load, process priority, runtime, binaries, launch flags, input counts and checksums before starting. Preserve unsuccessful attempts and document changes before rerunning.

For each runtime, generate the specification before measurement. The [checker](../scripts/release_checks.py) reads the [target definitions](../../../../benchmarks/Zendiator.V21Benchmarks/analyze.py) and fixed work counts. Set `$runtime` to the actual runtime version and `$samples` to its directory of eight paired raw JSON reports. Run the repository analyzer for its build and CSV checks. The separate `score` command recomputes the ceilings without starting another process pair.

```powershell
$spec = "$runRoot/benchmarks/spec-$runtime.json"
python -I -B $checks spec $runtime > $spec
if ($LASTEXITCODE -ne 0) { throw "Invalid benchmark specification for $runtime" }
python -I -B $tool score --spec $spec --samples $samples
if ($LASTEXITCODE -ne 0) { throw "Performance check failed for $runtime" }
python -I -B $checks unions $unionSamples $runtime
if ($LASTEXITCODE -ne 0) { throw "Generated union check failed for $runtime" }
```

Require all 14 time ceilings and 12 allocation ceilings on each runtime. Inspect raw totals for every zero-byte case. Validate the alternating work and checksums before interpreting timings. A saved series proves only its recorded build and conditions.

For `$unionSamples`, save eight `--generated-unions` reports as `1.json` through `8.json`. Use version 2.1.0.0 on x64 with processor affinity 0xF. Require both registration and attribute forms to construct changing values and dispatch 16 million times per process. Each checksum must be −16,000,000. Require zero total bytes in every measured window and a median at most 1.66 ns per form.

## Six-library comparison

Set `$comparison` to a report in the [comparison.json format](../../../../docs/benchmarks/2.1.0/comparison.json) for the measured commit. Include the per-process `operations` and `allocatedTotal` from each `complete.json` when aggregating the six observations. The driver's `paired.json` alone lacks those raw totals. Preserve distinct session IDs and paired report hashes for the two runtimes.

Verify the exact source and package identities separately. The command checks the [workload matrix](../../../../benchmarks/representative.json) with LF or CRLF line endings and recalculates rankings. Require both runtimes, 14 workloads each and the smallest unrounded time and allocation for every workload. Report all ties. Keep Immediate's missing notification case out of the denominator.

```powershell
python -I -B $checks competition $comparison --sha $sha
if ($LASTEXITCODE -ne 0) { throw 'Six-library comparison failed' }
```

## Public packages

Use the release tag, CI package manifest and its adjacent archives. Review the two [README](../../../../README.md) examples before executing them. The [consumer specification](../fixtures/nuget.json) pins the 2.1.0 validation SDKs. Keep the six package IDs and update the SDKs deliberately for a new run.

```powershell
$consumer = (Resolve-Path -LiteralPath './.agents/skills/verify-zendiator/fixtures/nuget.json').ProviderPath
$proof = python -I -B $tool nuget $id --repo $candidate --tag $tag --sha $sha --manifest $manifest --spec $consumer | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $proof.status -ne 'pass') { throw 'Public package verification incomplete' }
python -I -B $tool record $id public pass --repo $candidate --sha $sha --evidence "$($proof.folder)/result.json"
if ($LASTEXITCODE -ne 0) { throw 'Cannot record public package evidence' }
```

Check the repository signatures, unsigned ZIP members, framework-specific runtime assets and analyzer-only CodeFixes package. In fresh SDK 10 and 11 consumers, require `42` for the first request and `25%` then `75%` for PubSub. Keep the log for a listed package that still returns 404. Wait for propagation before another explicit attempt. Record the other verified goals with their own relative evidence paths and finish with `status <id> --repo $candidate --require-complete`.
