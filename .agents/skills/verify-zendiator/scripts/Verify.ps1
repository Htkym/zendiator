[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Doctor', 'Drive')][string] $Mode,
    [Parameter(Mandatory)][string] $PackageManifest,
    [Parameter(Mandatory)][string] $PackagesDir,
    [string] $WorkingDir,
    [string] $EvidenceDir,
    [ValidateSet('packages', 'dispatch', 'di', 'stream', 'union', 'adapters', 'pubsub', 'codefix')]
    [string[]] $Cases = @('packages', 'dispatch', 'di', 'stream', 'union', 'adapters', 'pubsub', 'codefix'),
    [switch] $NativeAot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Get-Sha256([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Write-Json([string] $Path, $Value) {
    ConvertTo-Json -InputObject $Value -Depth 10 | Set-Content -LiteralPath $Path -Encoding utf8
}

function Invoke-Step([string] $Name, [string] $Executable, [string[]] $Arguments, [int] $ExpectedExit = 0) {
    $log = Join-Path $EvidenceDir "$Name.log"
    Write-Host "Running $Name"
    & $Executable @Arguments 2>&1 | Out-File -LiteralPath $log -Encoding utf8 -Width 32767
    $exit = $LASTEXITCODE
    $steps.Add(@{
        name = $Name; executable = $Executable; arguments = $Arguments; directory = (Get-Location).Path
        exitCode = $exit; expectedExitCode = $ExpectedExit; log = $log; sha256 = Get-Sha256 $log
    })
    Write-Json "$EvidenceDir/steps.json" $steps.ToArray()
    if ($exit -ne $ExpectedExit) { throw "$Name exited $exit, expected $ExpectedExit. See $log" }
    $log
}

function Require-Output([string] $Log, [string[]] $Patterns) {
    $output = Get-Content -LiteralPath $Log -Raw
    foreach ($pattern in $Patterns) {
        if ($output -cnotmatch $pattern) { throw "Expected pattern $pattern in $Log" }
    }
}

function Invoke-Smoke([string] $Name, [string] $Script, [string[]] $Options = @()) {
    Invoke-Step $Name $pwsh (@(
        '-NoProfile', '-NonInteractive', '-File', "$repo/scripts/$Script.ps1",
        '-PackageVersion', $version, '-PackagesDir', $feed, '-WorkingDir', "$WorkingDir/$Name"
    ) + $Options)
}

function Copy-Sample([string] $Name) {
    $files = @(git -C $repo ls-files -- "samples/$Name")
    if ($LASTEXITCODE -ne 0 -or $files.Count -eq 0) { throw "No tracked sample files for $Name" }
    foreach ($file in $files) {
        $destination = "$WorkingDir/$file"
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath "$repo/$file" -Destination $destination
    }
    "$WorkingDir/samples/$Name/$Name.csproj"
}

function Add-PackageReference($Project, $Group, [string] $Id) {
    $reference = $Project.CreateElement('PackageReference')
    $reference.SetAttribute('Include', $Id)
    $reference.SetAttribute('Version', "[$version]")
    $null = $Group.AppendChild($reference)
    $reference
}

function Invoke-Sample([string] $Name, [string] $Project, [string[]] $Patterns, [string] $Framework = 'net10.0', [string[]] $Options = @()) {
    $null = Invoke-Step "$Name-restore" $dotnet (@('restore', $Project) + $restoreOptions)
    $null = Invoke-Step "$Name-build" $dotnet (@('build', $Project) + $buildOptions)
    $assembly = (Split-Path -LeafBase $Project) + '.dll'
    $log = Invoke-Step "$Name-run" $dotnet (@("$(Split-Path -Parent $Project)/bin/Release/$Framework/$assembly") + $Options)
    Require-Output $log $Patterns
}

$repo = git -C $PSScriptRoot rev-parse --show-toplevel
if ($LASTEXITCODE -ne 0) { throw 'The verifier must run from its Git checkout.' }
$head = git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the source commit.' }
$sourceTree = git -C $repo rev-parse 'HEAD:src'
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the product source tree.' }
$PackageManifest = (Resolve-Path -LiteralPath $PackageManifest).Path
$PackageManifest = (Resolve-Path -LiteralPath $PackageManifest).Path
$manifest = Get-Content -LiteralPath $PackageManifest -Raw | ConvertFrom-Json -AsHashtable
$manifestHash = Get-Sha256 $PackageManifest
$version = $manifest["Version"]
if ($head -cne $manifest["SourceCommit"] -or $version -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'Check out the candidate in the package manifest and supply its exact package version.'
}
$packageAssets = [ordered]@{}
foreach ($id in 'Zendiator', 'Zendiator.Abstractions', 'Zendiator.PubSub', 'Zendiator.Testing', 'Zendiator.AspNetCore') {
    $packageAssets[$id] = @("lib/net10.0/$id.dll", "lib/net11.0/$id.dll")
}
$packageAssets['Zendiator'] += 'analyzers/dotnet/cs/Zendiator.SourceGenerator.dll'
$packageAssets['Zendiator.CodeFixes'] = @('analyzers/dotnet/cs/Zendiator.CodeFixes.dll', 'analyzers/dotnet/cs/Zendiator.CodeFixes.Analyzers.dll')
$packages = [ordered]@{}
$assets = [ordered]@{}
$packageRecords = @($manifest["Files"] | Where-Object Name -Like '*.nupkg')
if ($packageRecords.Count -ne $packageAssets.Count) { throw "The release manifest must describe the $($packageAssets.Count) installable packages." }
foreach ($id in $packageAssets.Keys) {
    $name = "$id.$version.nupkg"
    $package = (Resolve-Path -LiteralPath (Join-Path $PackagesDir $name)).Path
    $digest = Get-Sha256 $package
    $records = @($packageRecords | Where-Object Name -CEQ $name)
    if ($records.Count -ne 1 -or $digest -ine $records[0].SHA256) { throw "Package SHA-256 does not match for $name" }
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry("$id.nuspec").Open())
        try { [xml] $spec = $reader.ReadToEnd() }
        finally { $reader.Dispose() }
        $metadata = $spec.package.metadata
        if ($metadata.id -cne $id -or $metadata.version -cne $version -or $metadata.repository.commit -cne $head) {
            throw "Unexpected ID, version or source commit in $name"
        }
        $packages[$id] = @{ path = $package; sha256 = $digest; file = $name }
        foreach ($member in $packageAssets[$id]) {
            $stream = $zip.GetEntry($member).Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
            finally { $stream.Dispose() }
            $assets[$member] = @{ package = $id; member = $member; sha256 = $hash }
        }
    }
    finally { $zip.Dispose() }
}
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$pwsh = (Get-Process -Id $PID).Path
Push-Location -LiteralPath $repo
try {
    $sdk = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^11\.') { throw 'The checkout requires a .NET 11 SDK.' }
    $availableSdks = @(& $dotnet --list-sdks)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot list installed .NET SDKs.' }
}
finally { Pop-Location }
if ('union' -in $Cases -and -not ($availableSdks -match '^11\.0\.\d+ \[')) {
    throw 'The request union smoke requires the .NET 11 SDK.'
}
$doctor = [ordered]@{
    candidate = $head; sourceTree = $sourceTree; version = $version
    packageManifest = (Resolve-Path -LiteralPath $PackageManifest).Path; manifestSha256 = $manifestHash
    packages = $packages; assets = $assets; dotnet = $dotnet; sdk = $sdk; installedSdks = $availableSdks
}
if ($Mode -eq 'Doctor') {
    ConvertTo-Json -InputObject $doctor -Depth 10
    return
}
if (!$WorkingDir -or !$EvidenceDir) { throw 'Drive requires a new scratch directory and a new evidence directory.' }
$WorkingDir = [IO.Path]::GetFullPath($WorkingDir)
$EvidenceDir = [IO.Path]::GetFullPath($EvidenceDir)
foreach ($path in $WorkingDir, $EvidenceDir) {
    if (Test-Path -LiteralPath $path) { throw "Drive requires a new directory: $path" }
}
if ([IO.Path]::GetRelativePath($WorkingDir, $EvidenceDir) -notmatch '^\.\.(?:[/\\]|$)' -or
    [IO.Path]::GetRelativePath($EvidenceDir, $WorkingDir) -notmatch '^\.\.(?:[/\\]|$)') {
    throw 'Scratch and evidence must be separate directories.'
}
$feed = "$WorkingDir/feed"
New-Item -ItemType Directory -Path $feed, $EvidenceDir | Out-Null
foreach ($package in $packages.Values) {
    Copy-Item -LiteralPath $package.path -Destination $feed
    if ((Get-Sha256 "$feed/$($package.file)") -cne $package.sha256) { throw "Staged package changed: $($package.file)" }
}
Write-Json "$EvidenceDir/doctor.json" $doctor
Copy-Item -LiteralPath $PackageManifest -Destination "$EvidenceDir/package-input.json"
$steps = [Collections.Generic.List[object]]::new()
$start = [DateTimeOffset]::UtcNow
$cache = "$WorkingDir/cache"
$config = "$WorkingDir/NuGet.Config"
$packageProperty = "-p:ZendiatorPackageVersion=$version"
$restoreOptions = @('--configfile', $config, '--packages', $cache, '-p:NuGetAudit=false', $packageProperty)
$buildOptions = @('-c', 'Release', '--no-restore', '-p:UseSharedCompilation=false', '-nodeReuse:false', $packageProperty)
$aot = @()
if ($NativeAot) { $aot += '-Aot' }
$oldCache = $env:NUGET_PACKAGES
$oldSmokeKeep = $env:SMOKE_KEEP
$oldNodeReuse = $env:MSBUILDDISABLENODEREUSE
$oldSharedCompiler = $env:UseSharedCompilation

Push-Location -LiteralPath $WorkingDir
try {
    $env:NUGET_PACKAGES = $cache
    $env:SMOKE_KEEP = '1'
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:UseSharedCompilation = 'false'
    Copy-Item -LiteralPath "$repo/global.json" -Destination $WorkingDir
    '<Project><PropertyGroup><LangVersion>14.0</LangVersion><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>' |
        Set-Content -LiteralPath "$WorkingDir/Directory.Build.props" -Encoding utf8
    & "$repo/scripts/Write-PackageSmokeConfig.ps1" -Path $config -PackagesDir $feed
    Copy-Item -LiteralPath $config -Destination $EvidenceDir

    if ('packages' -in $Cases) {
        $log = Invoke-Smoke 'packages' 'package-smoke-test' $aot
        Require-Output $log @('Resolved lib/net10\.0/Zendiator\.dll', 'Resolved lib/net11\.0/Zendiator\.dll', 'Package smoke test passed')
        if ($NativeAot) {
            Require-Output $log @('Native net10\.0 returned RESULT 42', 'Native net11\.0 returned RESULT 42', 'Package AOT smoke test passed')
            $log = Invoke-Smoke 'native-matrix' 'aot-matrix-test' @('-OutDir', "$EvidenceDir/native-matrix")
            Require-Output $log 'AOT matrix passed'
        }
    }

    if ('dispatch' -in $Cases) {
        Invoke-Sample 'getting-started' (Copy-Sample 'Zendiator.Sample.GettingStarted') @(
            '^Send: 42|[\r\n]Send: 42', 'SendAsync: Hello, Ada!', 'StreamAsync: 20, 40'
        )
        Invoke-Sample 'generic-lookup' (Copy-Sample 'Zendiator.Sample.GenericLookup') @(
            'Product: Keyboard', 'Customer: Ada', 'Status: 3'
        )
        Invoke-Sample 'composed-app' (Copy-Sample 'Zendiator.Sample.ComposedApp') @(
            'Product: Keyboard', 'Read attempts after retry: 2', 'Read attempts after cache hit: 2',
            '(?m)^SendAll: 15, 16\r?$', '(?m)^SendAllAsync: 25, 26\r?$', 'StreamAsync: number=20, number=40'
        )
    }

    if ('di' -in $Cases) {
        $log = Invoke-Smoke 'di' 'di-package-smoke-test'
        Require-Output $log 'DI package smoke test passed'
        foreach ($name in 'Zendiator.Sample.Contracts', 'Zendiator.Sample.Application', 'Zendiator.Sample.Host') {
            $path = Copy-Sample $name
            [xml] $project = Get-Content -LiteralPath $path -Raw
            $sourceRefs = @($project.SelectNodes('/Project/ItemGroup/ProjectReference') |
                Where-Object { $_.Include.Replace('\','/') -like '*/src/*' })
            if ($sourceRefs.Count -eq 0) { throw "Missing source references to replace in $path" }
            foreach ($ref in $sourceRefs) {
                $id = [IO.Path]::GetFileNameWithoutExtension($ref.Include.Replace('\','/'))
                if ($id -ne 'Zendiator.SourceGenerator') {
                    $null = Add-PackageReference $project $ref.ParentNode $id
                }
                $null = $ref.ParentNode.RemoveChild($ref)
            }
            foreach ($property in $project.SelectNodes('/Project/PropertyGroup/InterceptorsNamespaces')) {
                $null = $property.ParentNode.RemoveChild($property)
            }
            $project.Save($path)
        }
        Invoke-Sample 'sample-host' $path @(
            'Created [0-9a-f-]+', 'Failed Name: Name must not be empty\.',
            '(?s)Invalidated purge cache (?<id>[0-9a-f-]+).*Audited purge \k<id>.*Published purge of \k<id>',
            'Parsed 2026', '(?m)^Reset cache\r?$', 'Legacy ping', '(?m)^Streamed '
        )
    }

    if ('stream' -in $Cases) {
        $log = Invoke-Smoke 'pooled' 'pooled-producer-package-smoke-test' (@('-OutDir', "$EvidenceDir/pooled") + $aot)
        Require-Output $log 'Pooled producer package smoke passed'
        $log = Invoke-Smoke 'struct-upstream' 'struct-upstream-package-smoke-test' $aot
        Require-Output $log @('STRUCT_UPSTREAM_PACKAGE_OK', 'SCOPED_DEPENDENCY_PACKAGE_OK', 'CARRIER_DEPENDENCY_PACKAGE_OK')
        $streamProject = "$WorkingDir/stream-before"
        New-Item -ItemType Directory -Path $streamProject | Out-Null
        Copy-Item -LiteralPath "$PSScriptRoot/../fixtures/StreamBefore.cs" -Destination "$streamProject/Program.cs"
        Copy-Item -LiteralPath "$repo/samples/Zendiator.Sample.GettingStarted/Zendiator.Sample.GettingStarted.csproj" -Destination "$streamProject/StreamBefore.csproj"
        Invoke-Sample 'stream-before' "$streamProject/StreamBefore.csproj" @(
            'Early exit: validate, authorize, session, open, move, close, release',
            'Validation failure: validate', 'Canceled before acquisition.'
        )
    }

    if ('union' -in $Cases) {
        $unionOptions = @()
        if ($NativeAot) { $unionOptions += '-PublishAot' }
        $log = Invoke-Smoke 'union' 'request-union-package-smoke-test' $unionOptions
        Require-Output $log @('PASSED global and extern-only', 'InlineNumbers 0 B/op', 'REQUEST-UNION DIAGNOSTICS ALL-OK')
    }

    if ('adapters' -in $Cases) {
        $testing = New-Item -ItemType Directory -Path "$WorkingDir/testing"
        Copy-Item -LiteralPath "$PSScriptRoot/../fixtures/Testing.cs" -Destination "$testing/Program.cs"
        [xml] $project = Get-Content -LiteralPath "$repo/samples/Zendiator.Sample.GettingStarted/Zendiator.Sample.GettingStarted.csproj" -Raw
        $null = Add-PackageReference $project ($project.SelectSingleNode('/Project/ItemGroup[PackageReference]')) 'Zendiator.Testing'
        $plan = $project.CreateElement('ZendiatorEmitExecutionPlan')
        $plan.InnerText = 'true'
        $null = $project.SelectSingleNode('/Project/PropertyGroup').AppendChild($plan)
        $project.Save("$testing/Testing.csproj")
        Invoke-Sample 'testing' "$testing/Testing.csproj" @('Invoice 42, one tax replacement')
        Require-Output "$testing/obj/ZendiatorPlan.md" @('PriceHandler', 'Invoice', 'flowchart LR')
        Copy-Item "$testing/obj/ZendiatorPlan.md" "$EvidenceDir/ZendiatorPlan.md"
        $api = Copy-Sample 'Zendiator.Sample.Api'
        Invoke-Sample 'api' $api @('201/400/403', '1004 activities', '1004 measurements') 'net11.0' @('--verify')
        foreach ($entry in @(
            "$testing/bin/Release/net10.0/Zendiator.Testing.dll",
            "$(Split-Path -Parent $api)/bin/Release/net11.0/Zendiator.AspNetCore.dll"
        )) {
            $target = Split-Path -Leaf (Split-Path -Parent $entry)
            if ((Get-Sha256 $entry) -cne $assets["lib/$target/$([IO.Path]::GetFileName($entry))"].sha256) { throw "Adapter hash differs in $entry" }
        }
        if ($NativeAot) {
            $log = Invoke-Step 'api-native' $pwsh @(
                '-NoProfile', '-NonInteractive', '-File', "$repo/scripts/Test-V2Native.ps1",
                '-PackageVersion', $version, '-PackagesDir', $feed, '-ScratchRoot', $WorkingDir
            )
            Require-Output $log @('201/400/403', '1004 activities', '1004 measurements')
        }
    }

    if ('pubsub' -in $Cases) {
        $template = "$repo/samples/Zendiator.Sample.GettingStarted/Zendiator.Sample.GettingStarted.csproj"
        foreach ($name in 'TopicRoutes', 'PubSub') {
            $directory = New-Item -ItemType Directory -Path "$WorkingDir/$name"
            Copy-Item -LiteralPath "$PSScriptRoot/../fixtures/$name.cs" -Destination "$directory/Program.cs"
            [xml] $project = Get-Content -LiteralPath $template -Raw
            $refs = $project.SelectSingleNode('/Project/ItemGroup[PackageReference]')
            $null = Add-PackageReference $project $refs 'Zendiator.PubSub'
            if ($name -eq 'TopicRoutes') {
                $project.Project.PropertyGroup.OutputType = 'Library'
            } else {
                $null = Add-PackageReference $project $refs 'Zendiator.Testing'
                $routes = $project.CreateElement('ProjectReference')
                $routes.SetAttribute('Include', '../TopicRoutes/TopicRoutes.csproj')
                $null = $refs.AppendChild($routes)
            }
            $project.Save("$directory/$name.csproj")
        }
        $consumer = "$WorkingDir/PubSub/PubSub.csproj"
        $expected = @('PUBSUB_OK bridge replay scope stream external-spy')
        Invoke-Sample 'pubsub' $consumer $expected
        $dll = "$WorkingDir/PubSub/bin/Release/net10.0/Zendiator.PubSub.dll"
        if ((Get-Sha256 $dll) -cne $assets['lib/net10.0/Zendiator.PubSub.dll'].sha256) { throw "PubSub hash differs in $dll" }
        if ($NativeAot) {
            . "$repo/scripts/Initialize-NativeToolchain.ps1"
            try {
                $rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
                $native = "$WorkingDir/PubSub/native"
                $options = @('-c', 'Release', '-r', $rid, '-o', $native, '-p:PublishAot=true', '-p:IlcTreatWarningsAsErrors=true',
                    '-p:TreatWarningsAsErrors=true', "-p:RestoreConfigFile=$config", $packageProperty)
                if ($IsWindows) { $options += '-p:IlcUseEnvironmentalTools=true' }
                $null = Invoke-Step 'pubsub-native-publish' $dotnet (@('publish', $consumer) + $options)
                $binary = if ($IsWindows) { 'PubSub.exe' } else { 'PubSub' }
                $log = Invoke-Step 'pubsub-native-run' "$native/$binary" @()
                Require-Output $log $expected
            }
            finally { $env:Path = $originalPath }
        }
    }

    if ('codefix' -in $Cases) {
        $probe = "$WorkingDir/fix"
        New-Item -ItemType Directory -Path "$probe/Consumer" | Out-Null
        Copy-Item -LiteralPath "$PSScriptRoot/../fixtures/FixHost" -Destination $probe -Recurse
        $hostProject = "$probe/FixHost/FixHost.csproj"
        Rename-Item -LiteralPath "$hostProject.in" -NewName 'FixHost.csproj'
        $consumer = "$probe/Consumer/Consumer.csproj"
        [xml] $project = Get-Content -LiteralPath "$repo/samples/Zendiator.Sample.GettingStarted/Zendiator.Sample.GettingStarted.csproj" -Raw
        $refs = $project.SelectSingleNode('/Project/ItemGroup[PackageReference]')
        $null = Add-PackageReference $project $refs 'Zendiator.Abstractions'
        $fixReference = Add-PackageReference $project $refs 'Zendiator.CodeFixes'
        $fixReference.SetAttribute('PrivateAssets', 'all')
        $project.Save($consumer)

        $before = "$EvidenceDir/codefix-before.cs"
        $control = "$EvidenceDir/codefix-control.cs"
        $after = "$EvidenceDir/codefix-after.cs"
        $source = [IO.File]::ReadAllText("$repo/samples/Zendiator.Sample.GettingStarted/Program.cs")
        $newline = [string][char]13 + [char]10
        $source = $source.Replace($newline, [string][char]10).Replace([string][char]10, $newline)
        $handler = 'public sealed class AddNumbersHandler'
        $composition = '[ZendiatorComposition("gettingStarted")]'
        $unmarked = $source.Replace("[Handler]$newline$handler", $handler)
        $unsupported = $source.Replace($composition, '[ZendiatorComposition("gettingStarted", ClosedServiceCache = (ClosedServiceCacheMode)999)]')
        if ($source -ceq $unmarked -or $source -ceq $unsupported) { throw 'Update the CodeFix inputs for the changed sample.' }
        [IO.File]::WriteAllText($before, $unmarked)
        [IO.File]::WriteAllText($control, $unsupported)
        Copy-Item -LiteralPath $before -Destination "$probe/Consumer/Program.cs"

        $null = Invoke-Step 'codefix-restore' $dotnet (@('restore', $consumer) + $restoreOptions)
        $log = Invoke-Step 'codefix-before-build' $dotnet (@('build', $consumer) + $buildOptions) 1
        Require-Output $log 'ZEN0035:.*(HandlerAttribute|AddNumbersHandler)'
        $items = Invoke-Step 'codefix-resolved-items' $dotnet @(
            'msbuild', $consumer, '-nologo', '-t:ResolveReferences', '-p:Configuration=Release', '-getItem:ReferencePath,Analyzer', $packageProperty
        )
        $null = Invoke-Step 'codefix-host-restore' $dotnet (@('restore', $hostProject) + $restoreOptions)
        $null = Invoke-Step 'codefix-host-build' $dotnet (@('build', $hostProject) + $buildOptions)
        $sdkEntry = $availableSdks | Where-Object { $_.StartsWith("$sdk [") } | Select-Object -First 1
        $sdkPath = [regex]::Match($sdkEntry, '\[(?<path>.+)\]$').Groups['path'].Value
        $workspaceHost = "$sdkPath/$sdk/DotnetTools/dotnet-format"
        $report = "$EvidenceDir/codefix-action.json"
        $null = Invoke-Step 'codefix-action' $dotnet @(
            "$probe/FixHost/bin/Release/net11.0/FixHost.dll", $workspaceHost, $items,
            "$probe/Consumer/Program.cs", $control, $after, $report
        )
        $action = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        $codefixEvidence = "$EvidenceDir/codefix-assets"
        New-Item -ItemType Directory -Path $codefixEvidence | Out-Null
        $restores = foreach ($id in 'Zendiator', 'Zendiator.Abstractions', 'Zendiator.CodeFixes') {
            $entry = "$cache/$($id.ToLowerInvariant())/$version"
            $restored = "$entry/$($packages[$id].file.ToLowerInvariant())"
            $metadata = Get-Content -LiteralPath "$entry/.nupkg.metadata" -Raw | ConvertFrom-Json
            $restoredSource = (Resolve-Path -LiteralPath $metadata.source).Path
            if ($restoredSource -ne (Resolve-Path -LiteralPath $feed).Path -or (Get-Sha256 $restored) -cne $packages[$id].sha256) {
                throw "Restore did not use the pinned $id package."
            }
            Copy-Item -LiteralPath "$entry/.nupkg.metadata" -Destination "$codefixEvidence/$id.nupkg.metadata"
            @{
                id = $id; source = $restoredSource; package = $restored; sha256 = Get-Sha256 $restored
                metadata = "$codefixEvidence/$id.nupkg.metadata"
                metadataSha256 = Get-Sha256 "$entry/.nupkg.metadata"
            }
        }
        Copy-Item -LiteralPath $after -Destination "$probe/Consumer/Program.cs"
        $null = Invoke-Step 'codefix-after-build' $dotnet (@('build', $consumer, '-p:EmitCompilerGeneratedFiles=true',
            "-p:CompilerGeneratedFilesOutputPath=$EvidenceDir/codefix-generated") + $buildOptions)
        $bin = "$probe/Consumer/bin/Release/net10.0"
        $log = Invoke-Step 'codefix-after-run' $dotnet @("$bin/Consumer.dll")
        if (((Get-Content -LiteralPath $log) -join '|') -cne 'Send: 42|SendAsync: Hello, Ada!|StreamAsync: 20, 40') {
            throw "Unexpected corrected consumer output in $log"
        }
        $usedAssets = foreach ($path in $action.provider.Location, $action.generator.location, $action.migration.location, "$bin/Zendiator.dll", "$bin/Zendiator.Abstractions.dll") {
            $prefix = if ($path -in "$bin/Zendiator.dll", "$bin/Zendiator.Abstractions.dll") { 'lib/net10.0' } else { 'analyzers/dotnet/cs' }
            $member = $assets["$prefix/$([IO.Path]::GetFileName($path))"]
            $digest = Get-Sha256 $path
            if ($digest -cne $member.sha256) { throw "Consumed asset is different from the pinned package: $path" }
            $copy = Join-Path $codefixEvidence ([IO.Path]::GetFileName($path))
            Copy-Item -LiteralPath $path -Destination $copy
            @{ path = $path; archived = $copy; sha256 = $digest; member = $member.member; package = $member.package }
        }
        Write-Json "$EvidenceDir/codefix-provenance.json" @{
            inputs = @(foreach ($path in $before, $control, $after, $items) { @{path = $path; sha256 = Get-Sha256 $path} })
            restored = @($restores); loadedAssets = @($usedAssets); actionReportSha256 = Get-Sha256 $report
        }
    }

    foreach ($package in $packages.Values) {
        if ((Get-Sha256 $package.path) -cne $package.sha256 -or (Get-Sha256 "$feed/$($package.file)") -cne $package.sha256) {
            throw "Package changed during the drive: $($package.file)"
        }
    }
    if ((Get-Sha256 $PackageManifest) -cne $manifestHash) { throw 'Package manifest changed during the drive.' }
    $artifacts = [ordered]@{}
    foreach ($file in (Get-ChildItem -LiteralPath $EvidenceDir -Recurse -File | Sort-Object FullName)) {
        $relative = [IO.Path]::GetRelativePath($EvidenceDir, $file.FullName).Replace('\', '/')
        $artifacts[$relative] = Get-Sha256 $file.FullName
    }
    Write-Json "$EvidenceDir/receipt.json" @{
        status = 'PASS'; candidate = $head; sourceTree = $sourceTree; version = $version
        startedUtc = $start.ToString('o'); endedUtc = [DateTimeOffset]::UtcNow.ToString('o')
        completedCases = @($Cases | Select-Object -Unique); nativeAot = $NativeAot.IsPresent
        sourceManifestSha256 = $manifestHash; doctorSha256 = Get-Sha256 "$EvidenceDir/doctor.json"
        stepsSha256 = Get-Sha256 "$EvidenceDir/steps.json"
        workingDirectory = $WorkingDir; artifacts = $artifacts
    }
    Write-Output "$EvidenceDir/receipt.json"
}
finally {
    Pop-Location
    $env:NUGET_PACKAGES = $oldCache
    $env:SMOKE_KEEP = $oldSmokeKeep
    $env:MSBUILDDISABLENODEREUSE = $oldNodeReuse
    $env:UseSharedCompilation = $oldSharedCompiler
}
