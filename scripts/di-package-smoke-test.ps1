param(
    [Parameter(Mandatory = $true)][string]$PackageVersion,
    [Parameter(Mandatory = $true)][string]$PackagesDir,
    [string]$WorkingDir = (Join-Path ([IO.Path]::GetTempPath()) ("zendiator-di-smoke-" + [Guid]::NewGuid().ToString("N"))),
    [string]$DependencySource = 'https://api.nuget.org/v3/index.json'
)

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false
$version = [System.Security.SecurityElement]::Escape($PackageVersion)
$WorkingDir = (New-Item -ItemType Directory -Path $WorkingDir).FullName

New-Item -ItemType Directory -Path "$WorkingDir/contracts", "$WorkingDir/app0", "$WorkingDir/app1", "$WorkingDir/app2", "$WorkingDir/host" -Force | Out-Null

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
"@ | Set-Content "$WorkingDir/contracts/Contracts.cs" -Encoding UTF8

foreach ($application in 'app0', 'app1', 'app2') {
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\contracts\contracts.csproj" />
    <PackageReference Include="Zendiator" Version="[$version]" />
  </ItemGroup>
</Project>
"@ | Set-Content "$WorkingDir/$application/$application.csproj" -Encoding UTF8
}

@"
using Microsoft.Extensions.DependencyInjection;
using Smoke.Contracts;
using Zendiator;

namespace Smoke.App0;

[Handler]
public sealed class PingHandler : IQueryHandler<Ping, int>
{
    public ValueTask<int> HandleAsync(Ping request, CancellationToken cancellationToken) => new(request.Value * 2);
}

public static class DependencyInjection
{
    public static IServiceCollection AddPings(this IServiceCollection services) => services.AddZendiator();
}
"@ | Set-Content "$WorkingDir/app0/Handlers.cs" -Encoding UTF8

@"
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Smoke.App1;

[ZendiatorComposition]
public sealed class OrdersMarker;

public readonly record struct GetOrderTotal(int Id) : IQuery<int>;

[Handler]
public sealed class GetOrderTotalHandler : IQueryHandler<GetOrderTotal, int>
{
    public ValueTask<int> HandleAsync(GetOrderTotal request, CancellationToken cancellationToken) => new(request.Id + 100);
}

public static class DependencyInjection
{
    public static IServiceCollection AddOrders(this IServiceCollection services) =>
        services.AddZendiator<OrdersMarker>(static configuration => configuration.ScanHandlers<OrdersMarker>());
}
"@ | Set-Content "$WorkingDir/app1/Orders.cs" -Encoding UTF8

@"
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Smoke.App2;

[ZendiatorComposition]
public sealed class BillingMarker;

public readonly record struct GetInvoiceTotal(int Id) : IQuery<int>;

[Handler]
public sealed class GetInvoiceTotalHandler : IQueryHandler<GetInvoiceTotal, int>
{
    public ValueTask<int> HandleAsync(GetInvoiceTotal request, CancellationToken cancellationToken) => new(request.Id + 200);
}

public static class DependencyInjection
{
    public static IServiceCollection AddBilling(this IServiceCollection services) =>
        services.AddZendiator<BillingMarker>(static configuration => configuration.AddHandler<GetInvoiceTotalHandler>());
}
"@ | Set-Content "$WorkingDir/app2/Billing.cs" -Encoding UTF8

@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\contracts\contracts.csproj" />
    <ProjectReference Include="..\app0\app0.csproj" />
    <ProjectReference Include="..\app1\app1.csproj" />
    <ProjectReference Include="..\app2\app2.csproj" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="10.0.0" />
  </ItemGroup>
</Project>
"@ | Set-Content "$WorkingDir/host/host.csproj" -Encoding UTF8

@"
using Smoke.App0;
using Microsoft.Extensions.DependencyInjection;
using Smoke.App1;
using Smoke.App2;
using Smoke.Contracts;

var services = new ServiceCollection();
services.AddPings().AddOrders().AddBilling();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var ping = await scope.ServiceProvider.GetRequiredService<global::Zendiator.IZendiator>().SendAsync(new Ping(21));
var order = await scope.ServiceProvider.GetRequiredService<Smoke.App1.Generated.OrdersMarker.IZendiator>().SendAsync(new Smoke.App1.GetOrderTotal(1));
var invoice = await scope.ServiceProvider.GetRequiredService<Smoke.App2.Generated.BillingMarker.IZendiator>().SendAsync(new Smoke.App2.GetInvoiceTotal(2));
Console.WriteLine($"RESULT {ping} {order} {invoice}");
return ping == 42 && order == 101 && invoice == 202 ? 0 : 1;
"@ | Set-Content "$WorkingDir/host/Program.cs" -Encoding UTF8

$previousPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = Join-Path $WorkingDir ('pkg-' + [IO.Path]::GetRandomFileName())
try {
    dotnet build "$WorkingDir/host/host.csproj" -c Release --configfile "$WorkingDir/NuGet.Config" -v minimal
    if ($LASTEXITCODE -ne 0) { throw "smoke build failed" }

    $output = dotnet "$WorkingDir/host/bin/Release/net10.0/host.dll"
    if ($LASTEXITCODE -ne 0) { throw "smoke run failed" }
    if ($output -notcontains "RESULT 42 101 202") { throw "unexpected smoke output: $output" }

    $runtimeFiles = Get-ChildItem "$WorkingDir/host/bin/Release/net10.0/" -Recurse | Select-Object -ExpandProperty Name
    foreach ($banned in @("Microsoft.CodeAnalysis", "MessagePipe", "Zendiator.SourceGenerator", "Zendiator.CodeFixes")) {
        if ($runtimeFiles -like "*$banned*") { throw "banned runtime asset found: $banned" }
    }
    $deps = Get-Content "$WorkingDir/host/bin/Release/net10.0/host.deps.json" -Raw
    foreach ($banned in @("CodeAnalysis", "MessagePipe", "Zendiator.SourceGenerator", "Zendiator.CodeFixes")) {
        if ($deps -match $banned) { throw "banned entry in deps.json: $banned" }
    }

    Write-Host "DI package smoke test passed (Zendiator $PackageVersion)."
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
