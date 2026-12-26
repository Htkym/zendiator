[CmdletBinding()]
param(
    [string]$PackagesDir = (Join-Path $PSScriptRoot '../artifacts/packages'),
    [string]$ScratchRoot = [IO.Path]::GetTempPath(),
    [string]$DependencySource = 'https://api.nuget.org/v3/index.json'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$version = ([xml](Get-Content -Raw (Join-Path $repo 'Directory.Build.props'))).Project.PropertyGroup.Version
$startingPoint = if (git -C $repo tag --points-at HEAD --list "v$version") { 'HEAD^' } else { 'HEAD' }
$tag = git -C $repo describe --first-parent --tags --abbrev=0 --match 'v[0-9]*' $startingPoint
if ($LASTEXITCODE -ne 0) { throw 'Fetch the release tags and their history before checking package compatibility.' }
$baseline = $tag.Substring(1)
$commit = git -C $repo rev-parse --verify "${tag}^{commit}"
if ($LASTEXITCODE -ne 0) { throw "Cannot resolve $tag." }
$tagProps = git -C $repo show "${commit}:Directory.Build.props"
if ($LASTEXITCODE -ne 0 -or ([xml]($tagProps -join [Environment]::NewLine)).Project.PropertyGroup.Version -ne $baseline) {
    throw "The package version in $tag does not match the release tag."
}
$current = [semver]$version
if ($current -lt [semver]$baseline) { throw "$version is older than $tag." }
$sameMajor = $current.Major -eq ([semver]$baseline).Major
$PackagesDir = (New-Item -ItemType Directory -Force $PackagesDir).FullName
$parent = (New-Item -ItemType Directory -Force $ScratchRoot).FullName
$scratch = (New-Item -ItemType Directory (Join-Path $parent ('zendiator-upgrade-' + [guid]::NewGuid().ToString('N')))).FullName
$source = Join-Path $scratch 'source'
$feed = Join-Path $scratch 'feed'
$config = Join-Path $scratch 'NuGet.Config'
Write-Host "Packing $version after $tag ($commit), using $scratch"

function Invoke-Sample([string]$output, [string]$scenario) {
    $lines = @(dotnet (Join-Path $output 'Zendiator.Sample.Host.dll'))
    $notifications = @($lines -match 'Invalidated purge cache |Audited purge ')
    if ($LASTEXITCODE -ne 0 -or $lines -notcontains 'Year 2026: Household-2026-1, Household-2026-2' -or
        $notifications.Count -ne 2 -or $notifications[0] -notmatch 'Invalidated purge cache ' -or
        $notifications[1] -notmatch 'Audited purge ' -or
        (($lines -like 'Streamed Household-*') -join ',') -ne 'Streamed Household-0,Streamed Household-1,Streamed Household-2') {
        throw "Sample failed ($scenario): $($lines -join [Environment]::NewLine)"
    }
    Write-Host "Passed: $scenario"
}

if ($sameMajor) {
    $zip = Join-Path $scratch 'baseline.zip'
    git -C $repo archive --format=zip "--output=$zip" $commit -- Directory.Build.props global.json README.md docs/icon src samples
    if ($LASTEXITCODE -ne 0) { throw "Could not export $tag." }
    Expand-Archive -LiteralPath $zip -DestinationPath $source
} else {
    Write-Host "Major version changed. API and binary compatibility checks against $tag do not apply."
}

foreach ($id in 'Zendiator.Abstractions','Zendiator','Zendiator.PubSub','Zendiator.AspNetCore','Zendiator.Testing','Zendiator.CodeFixes') {
    $validation = @()
    if ($sameMajor -and $id -ne 'Zendiator.CodeFixes' -and (Test-Path -LiteralPath "$source/src/$id/$id.csproj" -PathType Leaf)) {
        dotnet pack "$source/src/$id/$id.csproj" -c Release -o $feed "-p:RestoreSources=$DependencySource" -p:ContinuousIntegrationBuild=false
        if ($LASTEXITCODE -ne 0) { throw "Failed to pack $id from $tag." }
        $validation = @("-p:PackageValidationBaselineVersion=$baseline", "-p:PackageValidationBaselinePath=$feed/$id.$baseline.nupkg",
            '-p:ApiCompatEnableRuleCannotChangeParameterName=true')
    }
    dotnet pack "$repo/src/$id/$id.csproj" -c Release --no-build -o $PackagesDir @validation
    if ($LASTEXITCODE -ne 0) { throw "Package creation or API validation failed for $id." }
}

$mixedDir = (New-Item -ItemType Directory (Join-Path $scratch 'mixed')).FullName
$mixedProject = Join-Path $mixedDir 'Mixed.csproj'
Copy-Item -LiteralPath "$PackagesDir/Zendiator.$version.nupkg" -Destination $mixedDir
& "$PSScriptRoot/Write-PackageSmokeConfig.ps1" -Path $config -PackagesDir $mixedDir -DependencySource $DependencySource
$nextMajor = "$($current.Major + 1).$($current.Minor).0"
$nextMinor = "$($current.Major).$($current.Minor + 1).0"
$nextPatch = "$($current.Major).$($current.Minor).$($current.Patch + 1)"
foreach ($contracts in $nextMajor, $nextMinor, $nextPatch) {
    dotnet pack "$repo/src/Zendiator.Abstractions/Zendiator.Abstractions.csproj" -c Release --no-build -o $mixedDir "-p:PackageVersion=$contracts"
    if ($LASTEXITCODE -ne 0) { throw "Failed to prepare contracts $contracts for a mixed-version build." }
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Zendiator" Version="[$version]" />
    <PackageReference Include="Zendiator.Abstractions" Version="[$contracts]" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $mixedProject -Encoding utf8
    $mixed = @(dotnet build $mixedProject --configfile $config "-p:RestorePackagesPath=$scratch/mixed-packages" 2>&1)
    if ($contracts -ne $nextPatch) {
        if ($LASTEXITCODE -eq 0 -or !($mixed -match 'require matching major and minor versions')) {
            throw "Expected a major or minor version mismatch for $version and ${contracts}: $($mixed -join [Environment]::NewLine)"
        }
    } elseif ($LASTEXITCODE -ne 0) {
        throw "Expected patch compatibility for $version and ${contracts}: $($mixed -join [Environment]::NewLine)"
    }
    Write-Host "Passed: version check for runtime $version and contracts $contracts"
}

if ($sameMajor) {
@'
<Project>
  <ItemGroup>
    <ProjectReference Remove="../../src/Zendiator/Zendiator.csproj;../../src/Zendiator.Abstractions/Zendiator.Abstractions.csproj;../../src/Zendiator.SourceGenerator/Zendiator.SourceGenerator.csproj" />
    <PackageReference Include="Zendiator.Abstractions" Version="[$(ZendiatorPackageVersion)]" Condition="'$(MSBuildProjectName)' == 'Zendiator.Sample.Contracts' Or '$(MSBuildProjectName)' == 'Zendiator.Sample.Application'" />
    <PackageReference Include="Zendiator" Version="[$(ZendiatorPackageVersion)]" Condition="'$(MSBuildProjectName)' == 'Zendiator.Sample.Host'" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$source/samples/Directory.Build.targets" -Encoding utf8
    $project = "$source/samples/Zendiator.Sample.Host/Zendiator.Sample.Host.csproj"
    foreach ($case in @(@{ Name='previous'; Version=$baseline; Feed=$feed }, @{ Name='candidate'; Version=$version; Feed=$PackagesDir })) {
        $v = $case.Version
        $artifacts = Join-Path $scratch $case.Name
        & "$PSScriptRoot/Write-PackageSmokeConfig.ps1" -Path $config -PackagesDir $case.Feed -DependencySource $DependencySource
        dotnet build $project -c Release --artifacts-path $artifacts --configfile $config `
            "-p:RestorePackagesPath=$artifacts/packages" "-p:ZendiatorPackageVersion=$v" -p:ContinuousIntegrationBuild=false
        if ($LASTEXITCODE -ne 0) { throw "Cannot build the $tag sample against $v." }
        $output = "$artifacts/bin/Zendiator.Sample.Host/release"
        $libraries = (Get-Content -Raw "$output/Zendiator.Sample.Host.deps.json" | ConvertFrom-Json -AsHashtable).libraries
        foreach ($id in 'Zendiator', 'Zendiator.Abstractions') {
            if ($libraries["$id/$v"].type -ne 'package') { throw "Expected $id/$v from the isolated package feed." }
        }
        Invoke-Sample $output "source compiled against $v"
    }
    $old = "$scratch/previous/bin/Zendiator.Sample.Host/release"
    $new = "$scratch/candidate/bin/Zendiator.Sample.Host/release"
    Copy-Item -LiteralPath "$old/Zendiator.Sample.Host.dll" -Destination $new -Force
    Invoke-Sample $new 'previously compiled host and generated facade call the new handlers'
    Copy-Item -LiteralPath "$old/Zendiator.Sample.Application.dll","$old/Zendiator.Sample.Contracts.dll" -Destination $new -Force
    Invoke-Sample $new 'previously compiled host, handlers and generated facade run on the new runtime'
}

if ((Split-Path -Parent (Resolve-Path -LiteralPath $scratch).Path) -ne $parent.TrimEnd('\','/')) {
    throw "Unexpected scratch location: $scratch"
}
Remove-Item -Recurse -Force -LiteralPath $scratch
