# Zendiator 2.1 release checks

Keep the [eight consumer cases](README.md) and [package checks](packages.md). The commands below use the optional personal harness at `$HOME/.agents/scripts/agent_run.py`. Run them from the clean candidate checkout in PowerShell 7. Use a new run ID and retain earlier attempts.

```powershell
$tool = "$HOME/.agents/scripts/agent_run.py"
$id = 'release-21'
$sha = git rev-parse HEAD
$checks = './.agents/skills/verify-zendiator/scripts/release_checks.py'
$state = python -I -B $tool init $id --require perf.net10 --require perf.net11 --require unions.net10 --require unions.net11 --require peers --require public | ConvertFrom-Json
$runRoot = $state.root
```

## Performance

Use the [benchmark protocol](../../../../benchmarks/README.md). Compare a clean v2.0.0 baseline with the identified candidate. Freeze machine load, process priority, runtime, binaries, launch flags, input counts and checksums before starting. Preserve unsuccessful attempts and document changes before rerunning.

For each runtime, generate the specification before measurement. The [checker](../scripts/release_checks.py) reads the [target definitions](../../../../benchmarks/Zendiator.V21Benchmarks/analyze.py) and fixed work counts. Set `$runtime` to the actual runtime version and `$samples` to its directory of eight paired raw JSON reports. Run the repository analyzer for its build and CSV checks. The separate `score` command recomputes the ceilings without starting another process pair.

```powershell
$spec = "$runRoot/benchmarks/spec-$runtime.json"
python -I -B $checks spec $runtime > $spec
python -I -B $tool score --spec $spec --samples $samples
python -I -B $checks unions $unionSamples $runtime
```

Require all 14 time ceilings and 12 allocation ceilings on each runtime. Inspect raw totals for every zero-byte case. Validate the alternating work and checksums before interpreting timings. A saved series proves only its recorded build and conditions.

For `$unionSamples`, save eight `--generated-unions` reports as `1.json` through `8.json`. Require both registration and attribute forms to construct changing values and dispatch 16 million times per process. Each checksum must be −16,000,000. Require zero total bytes in every measured window and a median at most 1.66 ns per form.

## Six-library comparison

Pass the candidate's comparison report and full measured commit. Verify the exact source and package identities separately. The command checks the [workload matrix](../../../../benchmarks/representative.json) and recalculates rankings from six observations per entry. Require both runtimes, 14 workloads each and the smallest unrounded time and allocation for every workload. Report all ties. Keep Immediate's missing notification case out of the denominator.

```powershell
python -I -B $checks competition $comparison --sha $sha
```

## Public packages

Use the release tag, CI package manifest and its adjacent archives. Review the two [README](../../../../README.md) examples before executing them. The [consumer specification](../fixtures/nuget.json) pins the 2.1.0 validation SDKs. Keep the six package IDs and update the SDKs deliberately for a new run.

```powershell
$consumer = './.agents/skills/verify-zendiator/fixtures/nuget.json'
$proof = python -I -B $tool nuget $id --tag $tag --sha $sha --manifest $manifest --spec $consumer | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $proof.status -ne 'pass') { throw 'Public package verification incomplete' }
python -I -B $tool record $id public pass --sha $sha --evidence "$($proof.folder)/result.json"
```

Check the repository signatures, unsigned ZIP members, framework-specific runtime assets and analyzer-only CodeFixes package. In fresh SDK 10 and 11 consumers, require `42` for the first request and `25%` then `75%` for PubSub. Keep the log for a listed package that still returns 404. Wait for propagation before another explicit attempt. Record the other verified goals with their own relative evidence paths and finish with `status <id> --require-complete`.
