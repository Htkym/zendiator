[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaselineRoot,
    [Parameter(Mandatory)][string]$OutputDir,
    [string]$CandidateRoot = (Join-Path $PSScriptRoot '../..'),
    [ValidateSet('net10.0', 'net11.0')][string]$Framework = 'net11.0',
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$runtime = if ($Framework -eq 'net10.0') { '10.0.16' } else { '11.0.0' }
$roots = [ordered]@{
    baseline = (Resolve-Path -LiteralPath $BaselineRoot).Path
    candidate = (Resolve-Path -LiteralPath $CandidateRoot).Path
}
$tag = git -C $roots.baseline rev-parse --verify 'refs/tags/v2.0.0^{commit}'
if ((git -C $roots.baseline rev-parse HEAD) -ne $tag -or (git -C $roots.baseline status --porcelain)) {
    throw 'BaselineRoot must be a clean checkout of v2.0.0.'
}
$out = (New-Item -ItemType Directory -Path $OutputDir).FullName
$builds = @{}
foreach ($name in $roots.Keys) {
    $root = $roots[$name]
    $artifacts = Join-Path $out $name
    $baseline = $name -eq 'baseline'
    $bin = "$artifacts/bin/Zendiator.V21Benchmarks/release"
    dotnet build "$PSScriptRoot/Zendiator.V21Benchmarks.csproj" -c Release -f $Framework --artifacts-path $artifacts -o $bin `
        "-p:ZendiatorRoot=$root" "-p:BenchmarkBaseline=$baseline"
    if ($LASTEXITCODE) { throw "Failed to build $name." }
    $builds[$name] = @{
        Framework = $Framework
        SourceCommit = git -C $root rev-parse HEAD
        Dirty = [bool](git -C $root status --porcelain)
        Binary = "$bin/Zendiator.V21Benchmarks.dll"
        Hashes = @(Get-ChildItem -LiteralPath $bin -Filter 'Zendiator*.dll' | Get-FileHash -Algorithm SHA256 | Select-Object Path, Hash)
    }
}
$builds | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 "$out/builds.json"
$arguments = @(if ($ValidateOnly) { '--validate-only' })
$pairs = if ($ValidateOnly) { 1 } else { 8 }
for ($pair = 1; $pair -le $pairs; ++$pair) {
    $order = if ($pair % 2) { 'baseline', 'candidate' } else { 'candidate', 'baseline' }
    $samples = @{}
    for ($i = 0; $i -lt 2; ++$i) {
        $name = $order[$i]
        $json = dotnet ($builds[$name].Binary) @arguments
        if ($LASTEXITCODE) { throw "Pair $pair failed for $name." }
        $run = $json | ConvertFrom-Json
        if ($run.Runtime -ne $runtime -or ($IsWindows -and $run.Affinity -ne 15) -or $run.ValidateOnly -ne $ValidateOnly.IsPresent) {
            throw "Unexpected runtime, affinity or mode for $name."
        }
        $json | Set-Content -Encoding utf8 "$out/$pair-$name.json"
        $samples[$name] = $run.Samples
        $run.Samples | Select-Object @{ n = 'Pair'; e = { $pair } }, @{ n = 'Order'; e = { $i + 1 } }, `
            @{ n = 'Variant'; e = { $name } }, @{ n = 'ValidateOnly'; e = { $run.ValidateOnly } }, Case, Count, Checksum, ElapsedTicks, MeanNs, TotalBytes, BytesPerOp |
            Export-Csv -Encoding utf8 -Append "$out/samples.csv"
        Write-Host "Pair $pair/$pairs $name passed ($($run.Samples.Count) checksums)."
    }
    $common = @($samples.candidate | Where-Object Case -NotLike 'pubsub-*')
    if (!$common.Count -or (Compare-Object $samples.baseline $common -Property Case, Count, Checksum)) {
        throw "Different workloads or results for pair $pair."
    }
}
