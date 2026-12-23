param(
    [string]$PackageVersion = ([xml](Get-Content "$PSScriptRoot/../Directory.Build.props" -Raw)).Project.PropertyGroup.Version,
    [string]$PackagesDir = (Join-Path $PSScriptRoot ".." "artifacts" "packages"),
    [string]$OutDir = (Join-Path $PSScriptRoot ".." "artifacts" "aot" "hardening-1"),
    [string]$WorkingDir = (Join-Path ([IO.Path]::GetTempPath()) ("zendiator-aot-" + [Guid]::NewGuid().ToString("N"))),
    [switch]$ManagedOnly
)

$ErrorActionPreference = 'Stop'
$feed = (Resolve-Path -LiteralPath $PackagesDir).Path
$escapedVersion = [System.Security.SecurityElement]::Escape($PackageVersion)
$rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$originalPath = $env:Path
if (Test-Path -LiteralPath $WorkingDir) { $WorkingDir = Join-Path $WorkingDir ([Guid]::NewGuid().ToString('N')) }
$owned = New-Item -ItemType Directory -Path $WorkingDir
$WorkingDir = $owned.FullName
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$config = Join-Path $WorkingDir 'NuGet.Config'
& "$PSScriptRoot/Write-PackageSmokeConfig.ps1" -Path $config -PackagesDir $feed
$apps = @('di', 'asm')
foreach ($app in $apps) {
    New-Item -ItemType Directory -Path "$WorkingDir/$app" | Out-Null
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>14.0</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <IsAotCompatible>true</IsAotCompatible>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <IlcTreatWarningsAsErrors>true</IlcTreatWarningsAsErrors>
    <TrimmerTreatWarningsAsErrors>true</TrimmerTreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Zendiator" Version="[$escapedVersion]" />
    <PackageReference Include="Zendiator.Abstractions" Version="[$escapedVersion]" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="10.0.0" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath "$WorkingDir/$app/$app.csproj" -Encoding UTF8
}

@'
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace AotDi;

public readonly record struct ValuePing(int Value) : IRequest<int>;

[Handler]
public sealed class ValuePingHandler : IRequestHandler<ValuePing, int>
{
    public ValueTask<int> HandleAsync(ValuePing request, CancellationToken token) => new(request.Value * 2);
}

public sealed record Ping(int Value) : IQuery<int>;
[Handler]
public sealed class PingHandler : IQueryHandler<Ping, int>
{
    public ValueTask<int> HandleAsync(Ping request, CancellationToken cancellationToken) => new(request.Value * 2);
}

public sealed record DoWork : IRequest;
[Handler]
public sealed class DoWorkHandler : IRequestHandler<DoWork>
{
    public static bool Ran;
    public ValueTask HandleAsync(DoWork request, CancellationToken cancellationToken)
    {
        Ran = true;
        return default;
    }
}

[Middleware]
public sealed class LogBehavior<TRequest, TResponse> where TRequest : IRequest<TResponse>
{
    public static int Calls;
    public static LogBehavior<TRequest, TResponse>? Last;
    public void Before(in TRequest request)
    {
        Calls++;
        Last = this;
    }
}

public sealed record GetById<T>(string Id) : IRequest<string>;
[Handler]
public sealed class GetByIdHandler<T> : IRequestHandler<GetById<T>, string>
{
    public ValueTask<string> HandleAsync(GetById<T> request, CancellationToken cancellationToken) => new("id-" + request.Id);
}

public sealed record UserCreated(string Name) : INotification;
[Handler, HandlerOrder(-1)]
public sealed class WelcomeHandler : INotificationHandler<UserCreated>
{
    public static readonly List<string> Seen = new();
    public ValueTask HandleAsync(UserCreated notification, CancellationToken cancellationToken)
    {
        Seen.Add("welcome:" + notification.Name);
        return default;
    }
}
[Handler]
public sealed class AuditHandler : INotificationHandler<UserCreated>
{
    public ValueTask HandleAsync(UserCreated notification, CancellationToken cancellationToken)
    {
        WelcomeHandler.Seen.Add("audit:" + notification.Name);
        return default;
    }
}

public sealed record Pair(int A, int B) : IMultiRequest<int>, ISyncMultiRequest<int>;
[Handler, HandlerOrder(-1)]
public sealed class PairHandlerA : IRequestHandler<Pair, int>, ISyncRequestHandler<Pair, int>
{
    public ValueTask<int> HandleAsync(Pair request, CancellationToken cancellationToken) => new(request.A + request.B);
    public int Handle(Pair request, CancellationToken cancellationToken) => request.A + request.B;
}
[Handler]
public sealed class PairHandlerB : IRequestHandler<Pair, int>, ISyncRequestHandler<Pair, int>
{
    public ValueTask<int> HandleAsync(Pair request, CancellationToken cancellationToken) => new(request.A * request.B);
    public int Handle(Pair request, CancellationToken cancellationToken) => request.A * request.B;
}

public readonly ref struct ParseYear : ISyncRequest<int>
{
    public ParseYear(ReadOnlySpan<int> years) => Years = years;
    public ReadOnlySpan<int> Years { get; }
}
[Handler]
public sealed class ParseYearHandler : ISyncRequestHandler<ParseYear, int>
{
    public int Handle(scoped ParseYear request, CancellationToken cancellationToken)
    {
        var sum = 0;
        foreach (var year in request.Years)
            sum += year;
        return sum;
    }
}
public sealed record YearBox(int Year) : ISyncRequest<int>;
[Handler]
public sealed class YearBoxHandler : ISyncRequestHandler<YearBox, int>
{
    public int Handle(YearBox request, CancellationToken cancellationToken) => request.Year;
}

public sealed record GetNames(int Count) : IStreamRequest<string>;
public sealed record GNames<T>(int Count) : IStreamRequest<string>;

public sealed class NamesCursor : IAsyncEnumerator<string>
{
    public static int Opened;
    public static int Closed;
    private readonly int count;
    private readonly string prefix;
    private readonly CancellationToken token;
    private int next;
    private bool disposed;
    public string Current { get; private set; } = default!;

    public NamesCursor(int count, string prefix, CancellationToken token)
    {
        this.count = count;
        this.prefix = prefix;
        this.token = token;
        Opened++;
    }

    public ValueTask<bool> MoveNextAsync()
    {
        token.ThrowIfCancellationRequested();
        if (disposed || next >= count) return new(false);
        Current = prefix + next++;
        return new(true);
    }

    public ValueTask DisposeAsync()
    {
        Closed++;
        disposed = true;
        return default;
    }
}

[Handler]
public sealed class GetNamesHandler : IStreamSourceHandler<GetNames, string, NamesCursor>
{
    public ValueTask<NamesCursor> OpenAsync(GetNames request, CancellationToken cancellationToken) =>
        new(new NamesCursor(request.Count, "n-", cancellationToken));
}

[Handler]
public sealed class GNamesHandler<T> : IStreamSourceHandler<GNames<T>, string, NamesCursor>
{
    public ValueTask<NamesCursor> OpenAsync(GNames<T> request, CancellationToken cancellationToken) =>
        new(new NamesCursor(request.Count, "g-", cancellationToken));
}

[Middleware(Lifetime = ServiceLifetime.Scoped)]
public sealed class StreamLogMiddleware<TRequest, TItem> where TRequest : IStreamRequest<TItem>
{
    public static int Calls, Completed;
    public void Before(TRequest request) => Calls++;
    public void Finally(TRequest request) => Completed++;
}

[ZendiatorComposition("aot-native-stream")]
public sealed class Streams;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 1 || args[0] != (RuntimeFeature.IsDynamicCodeSupported ? "--expect-managed" : "--expect-native"))
            throw new InvalidOperationException("Unexpected runtime mode.");

        var services = new ServiceCollection();
        services.AddZendiator(static configuration =>
        {
            configuration.ScanHandlers<PingHandler>();
            configuration.AddHandler<GetByIdHandler<string>>();
            configuration.AddHandler<GetByIdHandler<int>>();
            configuration.AddOpenMiddleware(typeof(LogBehavior<,>));
        });
        services.AddZendiator<Streams>(static configuration =>
        {
            configuration.AddHandler<GetNamesHandler>();
            configuration.AddHandler<GNamesHandler<string>>();
            configuration.AddHandler<GNamesHandler<int>>();
            configuration.AddOpenMiddleware(typeof(StreamLogMiddleware<,>));
        });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var streams = scope.ServiceProvider.GetRequiredService<global::AotDi.Generated.Streams.IZendiator>();
        var failures = new List<string>();
        void Check(string id, bool ok, string detail)
        {
            Console.WriteLine($"{id} {(ok ? "OK" : "FAIL")} {detail}");
            if (!ok) failures.Add(id);
        }

        var pong = await mediator.SendAsync(new Ping(21));
        Check("AOT01", pong == 42, $"typed={pong}");
        Check("AOT03", LogBehavior<Ping, int>.Calls == 1, $"pipeline-calls={LogBehavior<Ping, int>.Calls}");

        var typedValue = await mediator.SendAsync(new ValuePing(21));
        var dynamicValue = await mediator.SendObjectAsync(new ValuePing(22));
        var closed = scope.ServiceProvider.GetServices<LogBehavior<ValuePing, int>>().Single();
        Check("AOT03V", typedValue == 42 && dynamicValue is 44 && LogBehavior<ValuePing, int>.Calls == 2 &&
            ReferenceEquals(closed, LogBehavior<ValuePing, int>.Last) &&
            !mediator.TrySendAsync(new object(), out _), $"struct={typedValue},dynamic={dynamicValue}");

        await mediator.SendAsync(new DoWork());
        Check("AOT02", DoWorkHandler.Ran, "void-ran");

        var name = await mediator.SendAsync(new GetById<string>("a"));
        Check("AOT04", name == "id-a", $"generic={name}");

        await mediator.PublishAsync(new UserCreated("ann"));
        Check("AOT05", WelcomeHandler.Seen.SequenceEqual(["welcome:ann", "audit:ann"]), $"notify={string.Join(",", WelcomeHandler.Seen)}");

        var all = await mediator.SendAllAsync(new Pair(2, 3));
        Check("AOT06", all.Length == 2 && all[0] == 5 && all[1] == 6, $"multi={string.Join(",", all)}");

        var year = mediator.Send(new YearBox(2026), CancellationToken.None);
        Span<int> years = stackalloc int[3] { 2000, 20, 6 };
        var sum = mediator.Send(new ParseYear(years), CancellationToken.None);
        Check("AOT07", year == 2026 && sum == 2026, $"sync={year},span={sum}");
        Span<int> pairResults = stackalloc int[3] { -1, -1, -1 };
        var written = mediator.SendAll(new Pair(2, 3), pairResults, CancellationToken.None);
        Check("AOT07S", written == 2 && pairResults[0] == 5 && pairResults[1] == 6 && pairResults[2] == -1, $"span-count={written}");

        var names = new List<string>();
        await foreach (var n in streams.StreamAsync(new GetNames(3))) names.Add(n);
        Check("AOT08", names.SequenceEqual(["n-0", "n-1", "n-2"]), $"stream={string.Join(",", names)}");
        Check("AOT09", StreamLogMiddleware<GetNames, string>.Calls == 1 && StreamLogMiddleware<GetNames, string>.Completed == 1, $"stream-pipe={StreamLogMiddleware<GetNames, string>.Calls}");

        var gnames = new List<string>();
        await foreach (var n in streams.StreamAsync(new GNames<string>(2))) gnames.Add(n);
        Check("AOT10", gnames.SequenceEqual(["g-0", "g-1"]) && NamesCursor.Opened == 2 && NamesCursor.Closed == 2, $"generic-stream={string.Join(",", gnames)}");

        var valueName = await mediator.SendAsync(new GetById<int>("v"));
        Check("AOT10V-req", valueName == "id-v" && LogBehavior<GetById<int>, string>.Calls == 1,
            $"valuetype-generic-request={valueName}");
        var openedBefore = NamesCursor.Opened;
        var closedBefore = NamesCursor.Closed;
        var valueNames = new List<string>();
        await foreach (var value in streams.StreamAsync(new GNames<int>(1))) valueNames.Add(value);
        Check("AOT10V-stream", valueNames.SequenceEqual(["g-0"]) &&
            NamesCursor.Opened == openedBefore + 1 && NamesCursor.Closed == closedBefore + 1 &&
            StreamLogMiddleware<GNames<int>, string>.Calls == 1 && StreamLogMiddleware<GNames<int>, string>.Completed == 1,
            $"valuetype-generic-stream={string.Join(",", valueNames)} opened={NamesCursor.Opened - openedBefore} closed={NamesCursor.Closed - closedBefore}");

        Check("AOT11", ReferenceEquals(mediator, scope.ServiceProvider.GetRequiredService<IZendiator>()), "di-first");
        Console.WriteLine(failures.Count == 0 ? "DI-APP ALL-OK" : $"DI-APP FAILURES {string.Join(",", failures)}");
        return failures.Count;
    }
}
'@ | Set-Content -LiteralPath "$WorkingDir/di/Program.cs" -Encoding UTF8

@'
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace AsmApp;

[ZendiatorComposition]
public sealed class Module;

public sealed record Ping(int Value) : IQuery<int>;

[Handler]
public sealed class PingHandler : IQueryHandler<Ping, int>
{
    public ValueTask<int> HandleAsync(Ping request, CancellationToken cancellationToken) => new(request.Value + 1);
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 1 || args[0] != (RuntimeFeature.IsDynamicCodeSupported ? "--expect-managed" : "--expect-native"))
            throw new InvalidOperationException("Unexpected runtime mode.");

        var services = new ServiceCollection();
        services.AddZendiator<Module>(static configuration => configuration.ScanHandlers<PingHandler>());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<global::AsmApp.Generated.Module.IZendiator>();
        var result = await mediator.SendAsync(new Ping(41));
        var ok = result == 42;
        Console.WriteLine($"AOT12 {(ok ? "OK" : "FAIL")} named={result}");
        Console.WriteLine(ok ? "ASM-APP ALL-OK" : "ASM-APP FAILURES AOT12");
        return ok ? 0 : 1;
    }
}
'@ | Set-Content -LiteralPath "$WorkingDir/asm/Program.cs" -Encoding UTF8

$previousPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = Join-Path $WorkingDir 'packages'
try {
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine the .NET SDK version.' }
    @("feed=$feed", "version=$PackageVersion", "rid=$rid", "sdk=$sdk", "managedOnly=$ManagedOnly") |
        Set-Content -LiteralPath "$OutDir/env.txt" -Encoding UTF8
    foreach ($app in $apps) {
        $project = "$WorkingDir/$app/$app.csproj"
        dotnet build $project -c Release --configfile $config -v minimal 2>&1 | Tee-Object "$OutDir/$app-build.log"
        if ($LASTEXITCODE -ne 0) { throw "$app package consumer build failed." }
        $managed = @(dotnet "$WorkingDir/$app/bin/Release/net10.0/$app.dll" --expect-managed 2>&1 | Tee-Object "$OutDir/$app-managed.log")
        $managed
        if ($LASTEXITCODE -ne 0 -or $managed -notcontains "$app-APP ALL-OK") { throw "$app managed run failed." }
    }
    if ($ManagedOnly) {
        Write-Host 'Managed matrix passed.'
        return
    }
    $nativeProperties = @()
    if ($IsWindows) {
        . "$PSScriptRoot/Initialize-NativeToolchain.ps1"
        $nativeProperties += '-p:IlcUseEnvironmentalTools=true'
    }
    foreach ($app in $apps) {
        $project = "$WorkingDir/$app/$app.csproj"
        $nativeDir = "$WorkingDir/$app/native"
        dotnet publish $project -c Release -r $rid -p:PublishAot=true --self-contained --disable-build-servers --configfile $config @nativeProperties -o $nativeDir -v minimal 2>&1 |
            Tee-Object "$OutDir/$app-publish.log"
        if ($LASTEXITCODE -ne 0) { throw "$app AOT publish failed." }
        $executable = if ($IsWindows) { "$app.exe" } else { $app }
        $native = @(& (Join-Path $nativeDir $executable) --expect-native 2>&1 | Tee-Object "$OutDir/$app-run.log")
        $native
        if ($LASTEXITCODE -ne 0 -or $native -notcontains "$app-APP ALL-OK") { throw "$app native run failed." }
    }
    Write-Host 'AOT matrix passed.'
}
finally {
    $env:NUGET_PACKAGES = $previousPackages
    if ($IsWindows) { $env:Path = $originalPath }
    if ($env:SMOKE_KEEP -ne '1' -and (Test-Path -LiteralPath $WorkingDir) -and (Resolve-Path -LiteralPath $WorkingDir).Path -eq $owned.FullName) {
        Remove-Item -LiteralPath $owned.FullName -Recurse -Force
    }
}
