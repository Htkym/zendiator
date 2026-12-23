[CmdletBinding()]
param(
    [string] $PackagesDir = (Join-Path $PSScriptRoot '../artifacts/packages'),
    [string] $PackageVersion = ([xml](Get-Content "$PSScriptRoot/../Directory.Build.props" -Raw)).Project.PropertyGroup.Version,
    [string] $ScratchRoot = [IO.Path]::GetTempPath()
)

$ErrorActionPreference = 'Stop'
$rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$work = New-Item -ItemType Directory -Path (Join-Path $ScratchRoot ('zendiator-native-' + [guid]::NewGuid().ToString('N')))
Write-Host "Testing $PackageVersion on $rid in $work"
Copy-Item "$PSScriptRoot/../samples/Zendiator.Sample.Api/Program.cs","$PSScriptRoot/../samples/Zendiator.Sample.Api/Zendiator.Sample.Api.csproj" -Destination $work
& "$PSScriptRoot/Write-PackageSmokeConfig.ps1" -Path "$work/NuGet.Config" -PackagesDir $PackagesDir
. "$PSScriptRoot/Initialize-NativeToolchain.ps1"
Push-Location $work
try {
    $project = 'Zendiator.Sample.Api.csproj'
    $properties = @("-p:ZendiatorPackageVersion=$PackageVersion", '-p:PublishAot=true',
        '-p:TreatWarningsAsErrors=true', '-p:IlcTreatWarningsAsErrors=true',
        "-p:RestorePackagesPath=$work-packages", '-p:CompilerGeneratedFilesOutputPath=generated')
    if ($IsWindows) { $properties += '-p:IlcUseEnvironmentalTools=true' }
    dotnet publish $project -c Release -r $rid -o "$work/native" @properties
    if ($LASTEXITCODE) { throw 'Native compilation failed.' }
    $plan = Get-Content obj/ZendiatorPlan.md -Raw
    if ($plan -notmatch 'flowchart LR' -or $plan -notmatch 'PositiveQuantity' -or $plan -notmatch 'CreateOrder') {
        throw 'Missing generated execution plan.'
    }
    $sample = Get-Content Program.cs -Raw
    $withoutPlan = $sample.Replace('EmitExecutionPlan = true', 'EmitExecutionPlan = false')
    if ($sample -ceq $withoutPlan) { throw 'Execution plan marker missing.' }
    Set-Content Program.cs $withoutPlan
    dotnet build $project -c Release --no-restore -r $rid @properties
    if ($LASTEXITCODE) { throw 'Rebuilding with generated files failed.' }
    if (Test-Path obj/ZendiatorPlan.md) { throw 'A disabled execution plan was left on disk.' }
    $executable = if ($IsWindows) { 'Zendiator.Sample.Api.exe' } else { 'Zendiator.Sample.Api' }
    & "$work/native/$executable" --verify
    if ($LASTEXITCODE) { throw 'Native API checks failed.' }
}
finally {
    if ($originalPath) { $env:Path = $originalPath }
    Pop-Location
}
