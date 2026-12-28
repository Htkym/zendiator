[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagesDir,
    [string]$PackageVersion = ([xml](Get-Content "$PSScriptRoot/../Directory.Build.props" -Raw)).Project.PropertyGroup.Version,
    [string]$DependencySource = 'https://api.nuget.org/v3/index.json',
    [string]$WorkingDir = (Join-Path ([IO.Path]::GetTempPath()) ('zendiator-unions-' + [Guid]::NewGuid().ToString('N'))),
    [ValidateSet('net10.0', 'net11.0')][string[]]$ContractsFramework = @('net10.0', 'net11.0'),
    [ValidateSet('net10.0', 'net11.0')][string]$AppFramework,
    [switch]$ControlOnly,
    [switch]$PublishAot,
    [ValidateSet('reference', 'implementation')][string[]]$AssemblyKind = @('reference', 'implementation')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Get-GeneratedDispatchHashes([string]$Directory) {
    $files = Get-ChildItem -LiteralPath $Directory -Recurse -File -Filter '*.g.cs' |
        Where-Object { $_.Directory.Name -like '*.ZendiatorGenerator' } | Sort-Object Name
    foreach ($file in $files) {
        if ($file.Name -ceq 'Zendiator.Plan.g.cs' -and [IO.File]::ReadAllText($file.FullName).Length -eq 0) { continue }
        "$($file.Name) $((Get-FileHash -LiteralPath $file.FullName).Hash)"
    }
}

$feed = (Resolve-Path -LiteralPath $PackagesDir).Path
$fixture = Join-Path $PSScriptRoot '../tests/Zendiator.RequestUnion.Tests'
$matrix = foreach ($contractsTarget in $ContractsFramework | Select-Object -Unique) {
    foreach ($appTarget in ($contractsTarget, 'net11.0' | Select-Object -Unique)) {
        if ($AppFramework -and $appTarget -ne $AppFramework) { continue }
        foreach ($assembly in $AssemblyKind | Select-Object -Unique) {
            @{ Contracts = $contractsTarget; App = $appTarget; Assembly = $assembly }
        }
    }
}
if (!$matrix) { throw 'No compatible contract and consumer framework pair was selected.' }
$root = (New-Item -ItemType Directory -Path $WorkingDir).FullName
foreach ($entry in $matrix) {
    $contractsTarget = $entry.Contracts
    $appTarget = $entry.App
    $assembly = $entry.Assembly
    Write-Output "REQUEST-UNION SMOKE $contractsTarget -> $appTarget $assembly assembly"
    $working = (New-Item -ItemType Directory -Path "$root/$contractsTarget-$appTarget-$assembly").FullName
    $null = New-Item -ItemType Directory -Path "$working/contracts", "$working/app", "$working/fake", "$working/support" -Force
    $config = Join-Path $working 'NuGet.Config'
    & "$PSScriptRoot/Write-PackageSmokeConfig.ps1" -Path $config -PackagesDir $feed -DependencySource $DependencySource
    Copy-Item -LiteralPath "$PSScriptRoot/../samples/Zendiator.Sample.RequestUnions/global.json" -Destination $working
    Copy-Item -LiteralPath "$fixture/Contracts.cs" -Destination "$working/contracts"
    Copy-Item -LiteralPath "$fixture/Program.cs" -Destination "$working/app"
    Copy-Item -LiteralPath "$fixture/FakeUnionAttribute.cs" -Destination "$working/fake"
    $supportReference = if ($contractsTarget -eq 'net10.0') {
        Copy-Item -LiteralPath "$fixture/UnionSupport.cs" -Destination "$working/support"
        '<ProjectReference Include="../support/UnionSupport.csproj" />'
    }
    if ($appTarget -eq 'net10.0') {
        Copy-Item -LiteralPath "$fixture/UnionSupport.cs" -Destination "$working/app/LocalUnionSupport.cs"
    }
    @('#if SHADOW_DYNAMIC', 'global using @dynamic = System.Object;', '#endif') | Set-Content -LiteralPath "$working/app/DynamicAlias.cs" -Encoding utf8

    $version = [System.Security.SecurityElement]::Escape($PackageVersion)
    $produceReferenceAssembly = if ($assembly -eq 'implementation') { '<ProduceReferenceAssembly>false</ProduceReferenceAssembly>' }
    @"
<Project>
  <PropertyGroup>
    <TargetFramework>$contractsTarget</TargetFramework>
    <LangVersion>15.0</LangVersion>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <UseSharedCompilation>false</UseSharedCompilation>
  </PropertyGroup>
</Project>
"@ | Set-Content -LiteralPath "$working/Directory.Build.props" -Encoding utf8
    '<Project Sdk="Microsoft.NET.Sdk" />' | Set-Content -LiteralPath "$working/fake/FakeUnionAttribute.csproj" -Encoding utf8
    '<Project Sdk="Microsoft.NET.Sdk" />' | Set-Content -LiteralPath "$working/support/UnionSupport.csproj" -Encoding utf8
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>$produceReferenceAssembly</PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../fake/FakeUnionAttribute.csproj" Aliases="fake" />
    $supportReference
    <PackageReference Include="Zendiator.Abstractions" Version="[$version]" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath "$working/contracts/Contracts.csproj" -Encoding utf8
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$appTarget</TargetFramework>
    <OutputType>Exe</OutputType>
    <DisableTransitiveProjectReferences>true</DisableTransitiveProjectReferences>
    <PublishAot Condition="'`$(PublishSmokeApp)' == 'true'">true</PublishAot>
    <DefineConstants>`$(DefineConstants);`$(Scenario)</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../contracts/Contracts.csproj">
      <Aliases Condition="'`$(ProducerAlias)' == 'true'">producer</Aliases>
      <Aliases Condition="'`$(Scenario)' == 'ALIASED_CASE'">global,producer</Aliases>
    </ProjectReference>
    <ProjectReference Include="../fake/FakeUnionAttribute.csproj" Aliases="fake" />
    <ProjectReference Include="../support/UnionSupport.csproj" Condition="'$contractsTarget' == 'net10.0'">
      <Aliases Condition="'`$(SupportAlias)' == 'true'">support</Aliases>
    </ProjectReference>
    <PackageReference Include="Zendiator" Version="[$version]" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="10.0.0" />
  </ItemGroup>
  <Target Name="AliasFrameworkReference" BeforeTargets="CoreCompile" Condition="'`$(Scenario)' == 'ALIASED_ARGUMENT_EXCEPTION' Or '`$(TargetFramework)' == 'net11.0'">
    <ItemGroup>
      <ReferencePathWithRefAssemblies Update="@(ReferencePathWithRefAssemblies)" Condition="'%(Filename)' == 'System.Runtime'" Aliases="global,framework" />
    </ItemGroup>
  </Target>
</Project>
"@ | Set-Content -LiteralPath "$working/app/App.csproj" -Encoding utf8

    Push-Location -LiteralPath $working
    try {
        if ((dotnet --version) -notmatch '^11\.' -or $LASTEXITCODE -ne 0) { throw 'The smoke matrix requires the .NET 11 SDK.' }
        dotnet restore app/App.csproj --configfile $config --packages "$working/p"
        if ($LASTEXITCODE -ne 0) { throw 'Could not restore the request union smoke projects.' }
        $scenario = if ($ControlOnly) { 'CONTROL_ONLY' } else { 'VERIFY_DYNAMIC_MEMBER_ACCESS' }
        $build = @('build', 'app/App.csproj', '-c', 'Release', '--no-restore', '-p:EmitCompilerGeneratedFiles=true')
        $producer = if ($assembly -eq 'reference') { "contracts/obj/Release/$contractsTarget/ref/Contracts.dll" } else { "contracts/bin/Release/$contractsTarget/Contracts.dll" }
        if ($contractsTarget -eq 'net10.0') {
            $globalScenario = if ($ControlOnly) { 'CONTROL_ONLY' } else { 'SHADOW_DYNAMIC' }
            dotnet @build "-p:CompilerGeneratedFilesOutputPath=$working/global-generated" "-p:Scenario=$globalScenario"
            if ($LASTEXITCODE -ne 0) { throw 'Could not build with globally visible union support.' }
            $producerHash = (Get-FileHash -LiteralPath $producer).Hash
            dotnet "app/bin/Release/$appTarget/App.dll"
            if ($LASTEXITCODE -ne 0) { throw 'The globally visible support consumer failed.' }
            Remove-Item -LiteralPath "app/obj/Release/$appTarget/App.dll"
        }
        $build += '-p:SupportAlias=true'
        $validSources = Join-Path $working 'valid-generated'
        dotnet @build "-p:CompilerGeneratedFilesOutputPath=$validSources" "-p:Scenario=$scenario"
        if ($LASTEXITCODE -ne 0) { throw 'Could not build the request union smoke projects.' }
        if ((Test-Path -LiteralPath "contracts/obj/Release/$contractsTarget/ref/Contracts.dll") -ne ($assembly -eq 'reference')) {
            throw "Unexpected producer output for the $assembly assembly smoke."
        }
        if ($contractsTarget -eq 'net10.0' -and (Get-FileHash -LiteralPath $producer).Hash -cne $producerHash) {
            throw 'The producer assembly changed when only the consumer alias changed.'
        }
        if ($contractsTarget -eq 'net10.0') {
            Write-Output "PASSED global and extern-only support build with producer SHA-256 $producerHash"
        }
        dotnet "app/bin/Release/$appTarget/App.dll"
        if ($LASTEXITCODE -ne 0) { throw 'The request union smoke executable failed.' }
        if ($ControlOnly) { continue }

        $expectedFiles = @(Get-GeneratedDispatchHashes $validSources)
        foreach ($file in 'Generated_App.Composition.g.cs', 'Zendiator.Composition.g.cs') {
            if (!($expectedFiles -like "$file *")) { throw "The valid composition did not generate $file." }
        }
        $unionSource = Get-ChildItem -LiteralPath $validSources -Recurse -File -Filter 'Generated_App.Composition.g.cs' |
            Get-Content -Raw
        $expectedCases = 'global::UnionProbe.Contracts.ReferenceRequest', 'global::UnionProbe.Contracts.StructRequest'
        foreach ($union in 'global::SourceRequest<global::UnionProbe.Contracts.StructRequest>', 'global::UnionProbe.Contracts.MetadataRequest') {
            $signature = [regex]::Escape("SendAsync($union request,")
            $dispatch = [regex]::Match($unionSource, "(?m)^public [^\r\n]+ $signature[^{]+\{[^{}]*switch \(request\.Value\) \{(?<cases>[^{}]+?)^default:")
            $cases = $dispatch.Groups['cases'].Value
            $caseTypes = @([regex]::Matches($cases, '(?m)^case (?<type>.+) (?<item>\w+): return SendAsync\(\k<item>, token\);\r?$') |
                ForEach-Object { $_.Groups['type'].Value } | Sort-Object)
            if (!$dispatch.Success -or [regex]::Matches($cases, '(?m)^\s*case ').Count -ne $expectedCases.Count) {
                throw "Missing or extra switch cases in the generated SendAsync overload for $union."
            }
            if (($caseTypes -join ' ') -cne ($expectedCases -join ' ')) {
                throw "Unexpected generated cases for $union. Expected $expectedCases, found $caseTypes."
            }
        }
        if ($PublishAot -and $appTarget -eq 'net11.0') {
            $rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
            $nativeFlags = @()
            if ($IsWindows) {
                . "$PSScriptRoot/Initialize-NativeToolchain.ps1"
                $nativeFlags += '-p:IlcUseEnvironmentalTools=true'
            }
            dotnet publish app/App.csproj -c Release -r $rid -p:PublishSmokeApp=true @nativeFlags `
                -p:SupportAlias=true "-p:RestoreConfigFile=$config" "-p:RestorePackagesPath=$working/p" -o "$working/native"
            if ($LASTEXITCODE -ne 0) { throw 'Could not publish the Native AOT consumer.' }
            $native = if ($IsWindows) { "$working/native/App.exe" } else { "$working/native/App" }
            & $native
            if ($LASTEXITCODE -ne 0) { throw 'The Native AOT consumer failed.' }
        }
        Copy-Item -LiteralPath "$fixture/RejectedDeclarations.cs" -Destination "$working/app"
        $build += '--no-dependencies'
        $scenarios = [ordered]@{
            REJECT_CONFLICT = @('ManualRequest conflicts with an existing registration')
            REJECT_MISSING = @('MissingCases needs the same dispatch family')
            REJECT_EXTENSION_ROUTE = @('MissingCases needs the same dispatch family')
            REJECT_GENERIC_EXTENSION_ROUTE = @('MissingCases needs the same dispatch family')
            REJECT_RESULT = @('Incompatible needs the same dispatch family')
            REJECT_REQUEST_NULLABILITY = @('NullableCase needs the same dispatch family')
            REJECT_OVERLAP = @('Expected a non-nullable C# union for .*OverlappingCases')
            REJECT_DUPLICATE = @('MetadataRequest conflicts with an existing registration')
            REJECT_DUPLICATE_CONFIGURATION = @('Registrations for .*RejectedApp must use the same routes and middleware')
            REJECT_NOT_UNION = @('Expected a non-nullable C# union for int')
            REJECT_SYNC_ONLY = @('SyncOnlyCase needs the same dispatch family')
            REJECT_STREAM_ONLY = @('StreamOnlyCase needs the same dispatch family')
            REJECT_CASE_TYPE = @('Expected a non-nullable C# union for .*InvalidCaseType')
            REJECT_SOURCE_VALUE = @('Expected a non-nullable C# union for .*CustomValue')
            REJECT_METADATA_CONSTRUCTOR = @('Expected a non-nullable C# union for .*MalformedMetadata')
            REJECT_METADATA_VALUE = @('Expected a non-nullable C# union for .*MutableValue')
            REJECT_METADATA_MARKER = @(
                'Expected a non-nullable C# union for .*ForeignUnionMarker'
                'Expected a non-nullable C# union for .*MissingUnionInterface'
            )
        }
        foreach ($scenario in $scenarios.Keys) {
            $rejectedSources = Join-Path $working $scenario
            $warningOptions = @(if ($scenario -eq 'REJECT_REQUEST_NULLABILITY') { '-p:TreatWarningsAsErrors=false' })
            $messages = @(dotnet @build "-p:Scenario=$scenario" "-p:CompilerGeneratedFilesOutputPath=$rejectedSources" @warningOptions 2>&1)
            if ($LASTEXITCODE -eq 0) { throw "$scenario compiled successfully." }
            if ($scenario -eq 'REJECT_REQUEST_NULLABILITY' -and $messages -match '\bwarning CS8620:') {
                throw "$scenario emitted a nullability warning.`n$($messages -join [Environment]::NewLine)"
            }
            $errors = @($messages | Where-Object { $_ -match '\berror [A-Z]+\d+:' } | Sort-Object -Unique)
            $expectedErrors = @($scenarios[$scenario] | ForEach-Object { "RejectedDeclarations\.cs.*error ZEN2000:.*$_" })
            if ($scenario -eq 'REJECT_EXTENSION_ROUTE') {
                $expectedErrors += 'RejectedDeclarations\.cs.*error CS0234:(?=.*\bRejectedApp\b)(?=.*\bGenerated\b)'
            }
            if ($scenario -eq 'REJECT_SOURCE_VALUE') {
                $expectedErrors += 'RejectedDeclarations\.cs.*error CS0102:(?=.*\bCustomValue\b)(?=.*\bValue\b)'
            }
            if ($errors.Count -ne $expectedErrors.Count) {
                throw "Unexpected errors for $scenario.`n$($messages -join [Environment]::NewLine)"
            }
            foreach ($pattern in $expectedErrors) {
                if (!($errors -match $pattern)) {
                    throw "Missing diagnostic for '$pattern'.`n$($messages -join [Environment]::NewLine)"
                }
            }
            if ((@(Get-GeneratedDispatchHashes $rejectedSources) -join "`n") -cne ($expectedFiles -join "`n")) {
                throw "$scenario changed the valid composition's generated files or emitted extra dispatch code."
            }
            Write-Output "PASSED $scenario"
        }

        foreach ($scenario in 'REJECT_CONFLICT', 'REJECT_METADATA_CONSTRUCTOR', 'REJECT_METADATA_VALUE', 'REJECT_METADATA_MARKER') {
            $suppressedSources = Join-Path $working "suppressed-$scenario"
            dotnet @build "-p:Scenario=$scenario" -p:NoWarn=ZEN2000 "-p:CompilerGeneratedFilesOutputPath=$suppressedSources"
            if ($LASTEXITCODE -ne 0) { throw "$scenario could not be built with ZEN2000 suppressed." }
            if ((@(Get-GeneratedDispatchHashes $suppressedSources) -join "`n") -cne ($expectedFiles -join "`n")) {
                throw "$scenario changed the valid composition or emitted dispatch code with ZEN2000 suppressed."
            }
            dotnet "app/bin/Release/$appTarget/App.dll"
            if ($LASTEXITCODE -ne 0) { throw "$scenario did not fail fast at registration." }
        }

        $null = New-Item -ItemType Directory -Path 'identity'
        Copy-Item -LiteralPath 'app/App.csproj' -Destination 'identity'
        Copy-Item -LiteralPath "$fixture/IdentityCollision.cs" -Destination 'identity'
        dotnet restore identity/App.csproj --configfile $config --packages "$working/p"
        if ($LASTEXITCODE -ne 0) { throw 'Could not restore the assembly identity smoke project.' }
        $identityBuild = @('build', 'identity/App.csproj', '-c', 'Release', '--no-restore', '--no-dependencies', '-p:EmitCompilerGeneratedFiles=true')
        $identityBuild += '-p:SupportAlias=true'
        $identityScenarios = [ordered]@{
            REJECT_SHADOWED_CASE = 'Expected a non-nullable C# union for global::Shared.Choice'
            REJECT_WRONG_CASE = 'Expected a non-nullable C# union for global::Shared.Choice'
        }
        foreach ($scenario in $identityScenarios.Keys) {
            $identitySources = Join-Path $working $scenario
            $alias = $scenario -eq 'REJECT_WRONG_CASE'
            $messages = @(dotnet @identityBuild "-p:Scenario=$scenario" "-p:ProducerAlias=$alias" -p:WarningsNotAsErrors=CS0436 "-p:CompilerGeneratedFilesOutputPath=$identitySources" 2>&1)
            $errors = @($messages | Where-Object { $_ -match '\berror [A-Z]+\d+:' } | Sort-Object -Unique)
            if ($LASTEXITCODE -eq 0 -or $errors.Count -ne 1 -or $errors[0] -notmatch ('error ZEN2000:.*' + [regex]::Escape($identityScenarios[$scenario]))) {
                throw "Unexpected result for $scenario.`n$($messages -join [Environment]::NewLine)"
            }
            if (@(Get-GeneratedDispatchHashes $identitySources).Count -ne 0) { throw "$scenario emitted dispatch code." }
            Write-Output "PASSED $scenario"
        }
        foreach ($scenario in 'ALIASED_CASE', 'ALIASED_ARGUMENT_EXCEPTION', 'SHADOWED_ARGUMENT_EXCEPTION') {
            $alias = $scenario -eq 'ALIASED_CASE'
            dotnet @identityBuild "-p:Scenario=$scenario" "-p:ProducerAlias=$alias" "-p:CompilerGeneratedFilesOutputPath=$working/$scenario"
            if ($LASTEXITCODE -ne 0) { throw "$scenario could not be built." }
            dotnet "identity/bin/Release/$appTarget/App.dll"
            if ($LASTEXITCODE -ne 0) { throw "$scenario did not dispatch correctly." }
        }
        Write-Output 'REQUEST-UNION DIAGNOSTICS ALL-OK'
    }
    finally {
        Pop-Location
    }
}
exit 0
