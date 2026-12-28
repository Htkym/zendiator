param(
    [Parameter(Mandatory = $true)][string]$PackageVersion,
    [Parameter(Mandatory = $true)][string]$PackagesDir,
    [string]$WorkingDir = (Join-Path ([IO.Path]::GetTempPath()) ("zendiator-smoke-" + [Guid]::NewGuid().ToString("N"))),
    [switch]$Aot,
    [string]$DependencySource = 'https://api.nuget.org/v3/index.json'
)

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false
$version = [System.Security.SecurityElement]::Escape($PackageVersion)
$WorkingDir = (New-Item -ItemType Directory -Path $WorkingDir).FullName

New-Item -ItemType Directory -Path "$WorkingDir/contracts", "$WorkingDir/app", "$WorkingDir/host" -Force | Out-Null

& "$PSScriptRoot/Write-PackageSmokeConfig.ps1" -Path "$WorkingDir/NuGet.Config" -PackagesDir $PackagesDir -DependencySource $DependencySource

@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Zendiator.Abstractions" Version="[$version]" />
  </ItemGroup>
</Project>
"@ | Set-Content "$WorkingDir/contracts/contracts.csproj" -Encoding UTF8

@"
namespace Smoke.Contracts;

public readonly record struct Ping(int Value) : global::Zendiator.IQuery<int>;
public readonly record struct Values(int Value) : global::Zendiator.ISyncMultiRequest<int>;
"@ | Set-Content "$WorkingDir/contracts/Contracts.cs" -Encoding UTF8

@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\contracts\contracts.csproj" />
    <PackageReference Include="Zendiator.Abstractions" Version="[$version]" />
  </ItemGroup>
</Project>
"@ | Set-Content "$WorkingDir/app/app.csproj" -Encoding UTF8

@"
using Smoke.Contracts;

namespace Smoke.App;

public sealed class Marker;

[global::Zendiator.Handler]
public sealed class PingHandler : global::Zendiator.IQueryHandler<Ping, int>
{
    public ValueTask<int> HandleAsync(Ping request, CancellationToken cancellationToken) => new(request.Value * 2);
}

[global::Zendiator.Handler]
[global::Zendiator.HandlerOrder(Order = 0)]
public sealed class ValuesFirst : global::Zendiator.ISyncRequestHandler<Values, int>
{
    public int Handle(Values request, CancellationToken cancellationToken) => request.Value;
}

[global::Zendiator.Handler]
[global::Zendiator.HandlerOrder(Order = 1)]
public sealed class ValuesSecond : global::Zendiator.ISyncRequestHandler<Values, int>
{
    public int Handle(Values request, CancellationToken cancellationToken) => request.Value + 1;
}
"@ | Set-Content "$WorkingDir/app/Handlers.cs" -Encoding UTF8

@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\contracts\contracts.csproj" />
    <ProjectReference Include="..\app\app.csproj" />
    <PackageReference Include="Zendiator" Version="[$version]" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="10.0.0" />
  </ItemGroup>
</Project>
"@ | Set-Content "$WorkingDir/host/host.csproj" -Encoding UTF8

@"
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Smoke.Contracts;
using Smoke.Host;
using Zendiator;

var services = new ServiceCollection();
services.AddZendiator(static configuration =>
{
    configuration.ScanHandlers<Smoke.App.Marker>();
    configuration.ScanHandlers<Replay>();
    configuration.AddOpenMiddleware(typeof(Audit<,>));
});
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
var result = await mediator.SendAsync(new Ping(21));
Span<int> values = stackalloc int[3];
values[2] = -1;
var written = mediator.SendAll(new Values(20), values, default);
if (written != 2 || values[0] != 20 || values[1] != 21 || values[2] != -1) return 1;
var collected = mediator.SendAll(new Values(20));
if (collected is not [20, 21]) return 1;

var options = new JsonSerializerOptions { TypeInfoResolver = SmokeJson.Default.WithAddedModifier(IOutboxJson.Configure) };
options.MakeReadOnly();
var contract = (JsonTypeInfo<IOutbox>)options.GetTypeInfo(typeof(IOutbox));
var stored = JsonSerializer.Serialize<IOutbox>(new Replay(41), contract);
var replayed = JsonSerializer.Deserialize(stored, contract);
if (replayed is not Replay { Value: 41 } || await mediator.SendObjectAsync(replayed) is not 42) return 1;
if (Audit<Replay, int>.Calls != 1 || mediator.TrySendAsync(new object(), out _)) return 1;
try
{
    await mediator.SendObjectAsync(new object());
    return 1;
}
catch (ArgumentException error) when (error.ParamName == "request") { }
Console.WriteLine($"RESULT {result}");
return result == 42 ? 0 : 1;
"@ | Set-Content "$WorkingDir/host/Program.cs" -Encoding UTF8

@"
using System.Text.Json.Serialization;
using Zendiator;

namespace Smoke.Host;

[GenerateRequestJsonPolymorphism]
public partial interface IOutbox;

public readonly record struct Replay(int Value) : IRequest<int>, IOutbox
{
    [Handler]
    public static ValueTask<int> HandleAsync(Replay request, CancellationToken token) => new(request.Value + 1);
}

[Middleware]
public sealed class Audit<TRequest, TResponse> where TRequest : struct, IOutbox
{
    public static int Calls { get; private set; }
    public static void Before(in TRequest request) => Calls++;
}

[JsonSerializable(typeof(IOutbox), GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Replay))]
public partial class SmokeJson : JsonSerializerContext;
"@ | Set-Content "$WorkingDir/host/Outbox.cs" -Encoding UTF8

$previousPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = Join-Path $WorkingDir ('pkg-' + [IO.Path]::GetRandomFileName())
try {
    dotnet build "$WorkingDir/host/host.csproj" -c Release --configfile "$WorkingDir/NuGet.Config" -v minimal
    if ($LASTEXITCODE -ne 0) { throw "smoke build failed" }

    $frameworks = 'net10.0', 'net11.0'
    foreach ($framework in $frameworks) {
        $bin = "$WorkingDir/host/bin/Release/$framework"
        $output = dotnet "$bin/host.dll"
        if ($LASTEXITCODE -ne 0) { throw "smoke run failed for $framework" }
        if ($output -notcontains "RESULT 42") { throw "unexpected smoke output: $output" }

        $runtimeFiles = Get-ChildItem $bin -Recurse | Select-Object -ExpandProperty Name
        $deps = Get-Content "$bin/host.deps.json" -Raw
        foreach ($banned in "CodeAnalysis", "MessagePipe", "Zendiator.SourceGenerator", "Zendiator.CodeFixes") {
            if ($runtimeFiles -like "*$banned*") { throw "banned runtime asset found: $banned" }
            if ($deps -match $banned) { throw "banned entry in deps.json: $banned" }
        }
        $graph = $deps | ConvertFrom-Json -AsHashtable
        $libraries = $graph.targets[$graph.runtimeTarget.name]
        foreach ($id in 'Zendiator', 'Zendiator.Abstractions') {
            $member = "lib/$framework/$id.dll"
            if ($member -cnotin $libraries["$id/$PackageVersion"].runtime.Keys) {
                throw "Expected $member in the $framework application"
            }
            Write-Host "Resolved $member"
        }
    }

    $misuse = "$WorkingDir/host/AnalyzerMisuse.cs"
    @"
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
#if DECLARATIONS
using Zendiator.DependencyInjection;
#endif

namespace Smoke.Host;

public readonly record struct Missing(int Value) : IRequest<int>;

public sealed class Unmarked : IRequestHandler<Missing, int>
{
    public ValueTask<int> HandleAsync(Missing request, CancellationToken token) => new(request.Value);
}

[ZendiatorComposition]
public sealed class Broken
{
#if DECLARATIONS
    public static void Register(IServiceCollection services) => services.AddZendiator<Broken>(c => c.AddHandler<Unmarked>());
#else
    public static ValueTask<int> Send(IZendiator mediator) => mediator.SendAsync(new Missing(0));
#endif
}
"@ | Set-Content $misuse -Encoding UTF8
    try {
        foreach ($scenario in 'DECLARATIONS', 'CALL') {
            $diagnostics = dotnet build "$WorkingDir/host/host.csproj" -c Release --no-restore -v minimal "-p:DefineConstants=$scenario" 2>&1 | Out-String
            if ($LASTEXITCODE -eq 0) { throw "Invalid $scenario configuration compiled successfully." }
            $expected = if ($scenario -eq 'CALL') { 'ZEN2001' } else { 'ZEN0035','ZEN2002' }
            foreach ($id in $expected) {
                if ($diagnostics -notmatch "AnalyzerMisuse\.cs.*\b$id\b") { throw "Missing $id in analyzer output. $diagnostics" }
            }
        }
        Write-Host "Package analyzer diagnostics passed (ZEN0035, ZEN2001, ZEN2002)."
    }
    finally {
        Remove-Item -LiteralPath $misuse -Force
    }

    if ($Aot) {
        $rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
        $nativeFlags = @()
        if ($IsWindows) {
            . "$PSScriptRoot/Initialize-NativeToolchain.ps1"
            $nativeFlags += '-p:IlcUseEnvironmentalTools=true'
        }
        foreach ($framework in $frameworks) {
            dotnet publish "$WorkingDir/host/host.csproj" -c Release -f $framework -r $rid -p:PublishAot=true --self-contained --disable-build-servers @nativeFlags `
                "-p:RestoreConfigFile=$WorkingDir/NuGet.Config" -o "$WorkingDir/native/$framework" -v minimal
            if ($LASTEXITCODE -ne 0) { throw "AOT publish failed" }
            $native = if ($IsWindows) { "$WorkingDir/native/$framework/host.exe" } else { "$WorkingDir/native/$framework/host" }
            $nativeOutput = & $native
            if ($LASTEXITCODE -ne 0) { throw "AOT run failed" }
            if ($nativeOutput -notcontains "RESULT 42") { throw "unexpected AOT output: $nativeOutput" }
            Write-Host "Native $framework returned RESULT 42"
        }
        Write-Host "Package AOT smoke test passed (Zendiator $PackageVersion)."
    }

    Write-Host "Package smoke test passed (Zendiator $PackageVersion)."
}
finally {
    $env:NUGET_PACKAGES = $previousPackages
    if ($env:SMOKE_KEEP -ne "1" -and (Test-Path -LiteralPath $WorkingDir)) {
        $owned = Get-Item -LiteralPath $WorkingDir
        if ($owned.FullName -cne $WorkingDir -or $owned.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected scratch path $WorkingDir"
        }
        Remove-Item -LiteralPath $owned.FullName -Recurse -Force
    }
}
exit 0
