param(
    [Parameter(Mandatory = $true)][string] $PackageVersion,
    [Parameter(Mandatory = $true)][string] $PackagesDir,
    [Parameter(Mandatory = $true)][string] $WorkingDir,
    [switch] $Aot
)

$ErrorActionPreference = 'Stop'
$rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$originalPath = $env:Path
$escapedVersion = [System.Security.SecurityElement]::Escape($PackageVersion)
if (Test-Path -LiteralPath $WorkingDir) { $WorkingDir = Join-Path $WorkingDir ([Guid]::NewGuid().ToString('N')) }
$WorkingDir = (New-Item -ItemType Directory -Path $WorkingDir).FullName
$project = Join-Path $WorkingDir 'StructUpstreamSmoke.csproj'
$config = Join-Path $WorkingDir 'NuGet.Config'
& "$PSScriptRoot/Write-PackageSmokeConfig.ps1" -Path $config -PackagesDir $PackagesDir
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
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="10.0.0" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $project -Encoding UTF8
@'
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.Streaming;

namespace StructPackage;

public static class Program
{
    private static readonly ServiceProviderOptions Options = new() { ValidateScopes = true, ValidateOnBuild = true };

    public static async Task Main(string[] args)
    {
        if (args.Length != 1 || args[0] != (RuntimeFeature.IsDynamicCodeSupported ? "--expect-managed" : "--expect-native"))
            throw new InvalidOperationException("Unexpected runtime mode.");

        var services = new ServiceCollection();
        services.AddSingleton<Probe>();
        services.AddZendiator<App>(static c =>
        {
            c.AddHandler<ItemsHandler>();
            c.AddHandler<IteratorHandler>();
            c.UseMiddleware<Relay>();
        });
        await using var provider = services.BuildServiceProvider(Options);
        await using var scope = provider.CreateAsyncScope();
        var entry = scope.ServiceProvider.GetRequiredService<global::StructPackage.Generated.App.IZendiator>();
        var probe = provider.GetRequiredService<Probe>();
        PooledStream<Items, int> stream = entry.StreamAsync(new Items());
        var values = new List<int>();
        await foreach (var value in stream) values.Add(value);
        var sink = new Sink();
        await entry.StreamSource(new Items()).ConsumeAsync(sink);
        if (!values.SequenceEqual([0, 1]) || sink.Count != 2 || sink.Sum != 1)
            throw new InvalidOperationException("Struct source returned different results for enumeration and consumption.");

        IAsyncEnumerable<int> boxed = stream;
        await using (var cursor = boxed.GetAsyncEnumerator())
        {
            if (!await cursor.MoveNextAsync() || cursor.Current != 0)
                throw new InvalidOperationException("The interface route did not open an independent cursor.");
        }

        using var api = new CancellationTokenSource();
        using var enumeration = new CancellationTokenSource();
        await using (var cursor = entry.StreamAsync(new Items(), api.Token).GetAsyncEnumerator(enumeration.Token))
        {
            if (!await cursor.MoveNextAsync() || cursor.Current != 0)
                throw new InvalidOperationException("The two-token cursor did not open.");
            enumeration.Cancel();
            try
            {
                await cursor.MoveNextAsync();
                throw new InvalidOperationException("Cancellation did not stop the source.");
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken.IsCancellationRequested && !api.IsCancellationRequested)
            {
            }
        }
        if (probe.Started != 4 || probe.Opened != 4 || probe.Closed != 4 || probe.Completed != 4 || probe.Canceled != 1)
            throw new InvalidOperationException("A cursor or middleware lifecycle was skipped or repeated.");

        var iterator = entry.StreamAsync(new Iterator(3, probe));
        values.Clear();
        await foreach (var value in iterator) values.Add(value);
        await foreach (var value in iterator)
        {
            values.Add(value);
            break;
        }
        if (!values.SequenceEqual([0, 1, 2, 0]) || probe.IteratorClosed != 2)
            throw new InvalidOperationException("Iterator re-enumeration or cleanup failed.");

        VerifyScopedDependencies();
        await VerifyCarrierDependenciesAsync();
        Console.WriteLine("STRUCT_UPSTREAM_PACKAGE_OK");
    }

    private static void VerifyScopedDependencies()
    {
        var probe = new ScopedProbe();
        var services = new ServiceCollection();
        services.AddSingleton(probe);
        services.AddZendiator<ScopedApp>(static c => c.AddHandler<ScopedHandler>());
        using (var provider = services.BuildServiceProvider(Options))
        {
            using (var unused = provider.CreateScope())
            {
                _ = unused.ServiceProvider.GetRequiredService<global::StructPackage.Generated.ScopedApp.IZendiator>();
                if (probe.Constructed != 0 || probe.Released != 0 || probe.Calls != 0)
                    throw new InvalidOperationException("The unused mediator activated a scoped handler.");
                _ = unused.ServiceProvider.GetRequiredService<ScopedHandler>();
                if (probe.Constructed != 1 || probe.Released != 0 || probe.Calls != 0)
                    throw new InvalidOperationException("Explicit DI resolution failed to activate the scoped handler.");
            }
            if (probe.Constructed != 1 || probe.Released != 1 || probe.Calls != 0)
                throw new InvalidOperationException("DI did not release the unused handler exactly once.");
            using (var used = provider.CreateScope())
            {
                var entry = used.ServiceProvider.GetRequiredService<global::StructPackage.Generated.ScopedApp.IZendiator>();
                if (probe.Constructed != 1 || probe.Released != 1 || probe.Calls != 0)
                    throw new InvalidOperationException("The second scope activated the handler before dispatch.");
                if (entry.Send(new ScopedRequest(40)) != 42 || entry.Send(new ScopedRequest(41)) != 43)
                    throw new InvalidOperationException("Repeated Send did not reuse the second scoped handler.");
                if (probe.Constructed != 2 || probe.Released != 1 || probe.Calls != 2)
                    throw new InvalidOperationException("Repeated Send changed scoped activation or ownership.");
            }
            if (probe.Constructed != 2 || probe.Released != 2 || probe.Calls != 2)
                throw new InvalidOperationException("DI did not release the used handler exactly once.");
        }
        if (probe.Constructed != 2 || probe.Released != 2 || probe.Calls != 2)
            throw new InvalidOperationException("Provider disposal changed scoped ownership.");
        Console.WriteLine("SCOPED_DEPENDENCY_PACKAGE_OK");
    }

    private static async Task VerifyCarrierDependenciesAsync()
    {
        var probe = new CarrierProbe();
        var services = new ServiceCollection();
        services.AddSingleton(probe);
        services.AddZendiator<CarrierApp>(static c =>
        {
            c.AddHandler<CarrierHandler>();
            c.UseMiddleware<CarrierBeforeOne>();
            c.UseMiddleware<CarrierBeforeTwo>();
        });
        using (var provider = services.BuildServiceProvider(Options))
        {
            probe.Verify(0, 0, 0);
            using (var scope = provider.CreateScope())
            {
                var entry = scope.ServiceProvider.GetRequiredService<global::StructPackage.Generated.CarrierApp.IZendiator>();
                probe.Verify(0, 0, 0);
                if (await entry.SendAsync(new CarrierRequest(40)) != 43 || await entry.SendAsync(new CarrierRequest(41)) != 45)
                    throw new InvalidOperationException("Carrier Send results or receiver reuse differ.");
                probe.Verify(1, 0, 2);
            }
            probe.Verify(1, 1, 2);
        }
        probe.Verify(1, 1, 2);

        services.Remove(services.Single(descriptor => descriptor.ServiceType == typeof(CarrierHandler)));
        var missing = new CarrierProbe();
        services.AddSingleton(missing);
        using (var invalid = services.BuildServiceProvider(Options))
        using (var scope = invalid.CreateScope())
        {
            var entry = scope.ServiceProvider.GetRequiredService<global::StructPackage.Generated.CarrierApp.IZendiator>();
            try
            {
                await entry.SendAsync(new CarrierRequest(42));
                throw new InvalidOperationException("Dispatch succeeded without its registered handler.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains(nameof(CarrierHandler), StringComparison.Ordinal))
            {
            }
        }
        missing.Verify(1, 1, 1, missingHandler: true);
        probe.Verify(1, 1, 2);
        Console.WriteLine("CARRIER_DEPENDENCY_PACKAGE_OK");
    }
}

[ZendiatorComposition("struct-package")]
public sealed class App;

public sealed record Items : IStreamRequest<int>;
public sealed record Iterator(int Count, Probe Probe) : IStreamRequest<int>;

public sealed class Probe
{
    public int Started, Opened, Closed, Completed, Canceled, IteratorClosed;
}

[Handler]
internal sealed class ItemsHandler(Probe probe) : IStreamSourceHandler<Items, int, Leaf>
{
    public ValueTask<Leaf> OpenAsync(Items request, CancellationToken token)
    {
        probe.Opened++;
        return new(new Leaf(probe, token));
    }
}

internal struct Leaf(Probe probe, CancellationToken token) : IAsyncEnumerator<int>
{
    private int index = -1;
    public int Current => index;
    public ValueTask<bool> MoveNextAsync() { token.ThrowIfCancellationRequested(); return new(++index < 2); }
    public ValueTask DisposeAsync() { probe.Closed++; return default; }
}

[Handler]
public sealed class IteratorHandler : IStreamHandler<Iterator, int>
{
    public async IAsyncEnumerable<int> Handle(Iterator request, [EnumeratorCancellation] CancellationToken token)
    {
        try
        {
            for (var i = 0; i < request.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return i;
            }
        }
        finally
        {
            request.Probe.IteratorClosed++;
        }
    }
}

[Middleware]
public sealed class Relay(Probe probe)
{
    public void Before(Items request) => probe.Started++;

    public void Finally(Items request, Exception? error)
    {
        probe.Completed++;
        if (error is OperationCanceledException) probe.Canceled++;
    }
}

public sealed class Sink : IStreamSink<int>
{
    public int Count, Sum;
    public ValueTask<bool> OnNextAsync(int item, CancellationToken token) { Count++; Sum += item; return new(true); }
}

[ZendiatorComposition("scoped-package")]
public sealed class ScopedApp;

public readonly record struct ScopedRequest(int Value) : ISyncRequest<int>;

public sealed class ScopedProbe
{
    public int Constructed;
    public int Released;
    public int Calls;
}

[Handler(Lifetime = ServiceLifetime.Scoped)]
public sealed class ScopedHandler : ISyncRequestHandler<ScopedRequest, int>, IDisposable
{
    private readonly ScopedProbe probe;
    private readonly int instance;

    public ScopedHandler(ScopedProbe probe)
    {
        this.probe = probe;
        instance = ++probe.Constructed;
    }

    public int Handle(ScopedRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        probe.Calls++;
        return request.Value + instance;
    }

    public void Dispose()
    {
        probe.Released++;
    }
}

[ZendiatorComposition("carrier-package")]
public sealed class CarrierApp;

public sealed record CarrierRequest(int Value) : IRequest<int>;

public sealed class CarrierProbe
{
    private readonly object?[] receivers = new object?[3];
    private readonly int[] constructed = new int[3], released = new int[3], calls = new int[3];

    public void Construct(int role, object receiver)
    {
        receivers[role] ??= receiver;
        constructed[role]++;
    }

    public int Call(int role, object receiver)
    {
        if (constructed[role] != 1 || !ReferenceEquals(receivers[role], receiver) ||
            (role > 0 && calls[role - 1] != calls[role] + 1) || (role == 0 && calls[2] != calls[0]))
            throw new InvalidOperationException("Carrier middleware execution order or receiver identity changed.");
        return ++calls[role];
    }

    public void Release(int role, object receiver)
    {
        if (!ReferenceEquals(receivers[role], receiver))
            throw new InvalidOperationException("DI released a different carrier receiver.");
        released[role]++;
    }

    public void Verify(int constructionCount, int releaseCount, int callCount, bool missingHandler = false)
    {
        for (var role = 0; role < receivers.Length; role++)
        {
            var skipped = missingHandler && role == 2;
            if (constructed[role] != (skipped ? 0 : constructionCount) || released[role] != (skipped ? 0 : releaseCount) ||
                calls[role] != (skipped ? 0 : callCount))
                throw new InvalidOperationException("Carrier activation, warm reuse or DI ownership differ.");
        }
    }
}

[Middleware]
public sealed class CarrierBeforeOne : IDisposable
{
    private readonly CarrierProbe probe;
    public CarrierBeforeOne(CarrierProbe probe) { this.probe = probe; probe.Construct(0, this); }
    public CarrierRequest Before(CarrierRequest request, CancellationToken token)
    {
        probe.Call(0, this);
        return request with { Value = request.Value + 1 };
    }
    public void Dispose() => probe.Release(0, this);
}

[Middleware]
public sealed class CarrierBeforeTwo : IDisposable
{
    private readonly CarrierProbe probe;
    public CarrierBeforeTwo(CarrierProbe probe) { this.probe = probe; probe.Construct(1, this); }
    public CarrierRequest Before(CarrierRequest request, CancellationToken token)
    {
        probe.Call(1, this);
        return request with { Value = request.Value + 1 };
    }
    public void Dispose() => probe.Release(1, this);
}

[Handler]
public sealed class CarrierHandler : IRequestHandler<CarrierRequest, int>, IDisposable
{
    private readonly CarrierProbe probe;
    public CarrierHandler(CarrierProbe probe) { this.probe = probe; probe.Construct(2, this); }
    public ValueTask<int> HandleAsync(CarrierRequest request, CancellationToken token) => new(request.Value + probe.Call(2, this));
    public void Dispose() => probe.Release(2, this);
}

'@ | Set-Content -LiteralPath (Join-Path $WorkingDir 'Program.cs') -Encoding UTF8

function Assert-StructUpstreamResult([string[]] $OutputLines, [int] $ExitCode) {
    $OutputLines
    if ($ExitCode -ne 0 -or $OutputLines -notcontains 'STRUCT_UPSTREAM_PACKAGE_OK' -or
        $OutputLines -notcontains 'SCOPED_DEPENDENCY_PACKAGE_OK' -or $OutputLines -notcontains 'CARRIER_DEPENDENCY_PACKAGE_OK') {
        throw 'Struct upstream package run failed.'
    }
}

$previousPackages = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = Join-Path $WorkingDir 'packages'
try {
    dotnet build $project -c Release --configfile $config -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Struct upstream package build failed.' }
    $managed = @(dotnet (Join-Path $WorkingDir 'bin/Release/net10.0/StructUpstreamSmoke.dll') --expect-managed)
    Assert-StructUpstreamResult $managed $LASTEXITCODE
    if ($Aot) {
        $nativeProperties = @()
        if ($IsWindows) {
            . "$PSScriptRoot/Initialize-NativeToolchain.ps1"
            $nativeProperties += '-p:IlcUseEnvironmentalTools=true'
        }
        dotnet publish $project -c Release -r $rid -p:PublishAot=true --self-contained --configfile $config @nativeProperties -o (Join-Path $WorkingDir 'native') -v minimal
        if ($LASTEXITCODE -ne 0) { throw 'Struct upstream package AOT publish failed.' }
        $executable = if ($IsWindows) { 'StructUpstreamSmoke.exe' } else { 'StructUpstreamSmoke' }
        $native = @(& (Join-Path $WorkingDir "native/$executable") --expect-native)
        Assert-StructUpstreamResult $native $LASTEXITCODE
    }
}
finally {
    $env:NUGET_PACKAGES = $previousPackages
    if ($IsWindows) { $env:Path = $originalPath }
}
