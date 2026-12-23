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
if ($IsWindows -and !$env:VCToolsInstallDir) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -prerelease -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (!$vs) { throw 'Install the MSVC C++ build tools and Windows SDK.' }
    $originalPath = $env:Path
    $env:Path = "$env:SystemRoot\System32;$env:SystemRoot;$env:ProgramFiles\dotnet;$PSHOME"
    Import-Module "$vs/Common7/Tools/Microsoft.VisualStudio.DevShell.dll"
    Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
    $linker = (Get-Command link.exe -CommandType Application).Source
    if ($linker -notlike "*\VC\Tools\MSVC\*") { throw "Expected the MSVC linker, found $linker" }
}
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
    dotnet build $project -c Release --no-restore -r $rid @properties -t:Rebuild
    if ($LASTEXITCODE) { throw 'Rebuilding with generated files failed.' }
    $executable = if ($IsWindows) { 'Zendiator.Sample.Api.exe' } else { 'Zendiator.Sample.Api' }
    & "$work/native/$executable" --verify
    if ($LASTEXITCODE) { throw 'Native API checks failed.' }
}
finally {
    if ($originalPath) { $env:Path = $originalPath }
    Pop-Location
}
