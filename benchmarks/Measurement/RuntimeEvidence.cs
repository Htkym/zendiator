using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace Competitive.FoundatioRelease;

// The workload bodies retain their original untimed evidence calls.
internal static class FoundatioRuntimeEvidence
{
    public static void Begin(object benchmark) => ChildEvidence.Record(benchmark);

    public static void End(object benchmark)
    {
    }

    public static object Capture(string phase, string? runtimeConfig = null, string? deps = null) => new
    {
        phase,
        entryProtocol = "zendiator-shared-measurement-v2",
        runtimeEvidence = ArtifactEvidence.Runtime(runtimeConfig, deps),
        assemblies = ArtifactEvidence.Assemblies()
    };
}

internal static class MeasurementRuntime
{
    public static string TargetFramework { get; } = "net" + new FrameworkName(AppContext.TargetFrameworkName!).Version.ToString(2);
    public static string PackageLockPath => TargetFramework == "net11.0"
        ? Path.Combine("obj", "packages.net11.0.lock.json")
        : Path.Combine(".", "packages.lock.json");
    private static string ExpectedVersion => Environment.GetEnvironmentVariable("ZendiatorBenchmarkRuntime")
        ?? (TargetFramework == "net11.0" ? "11.0.0" : "10.0.14");

    public static void Verify()
    {
        var actual = RuntimeInformation.FrameworkDescription;
        if (actual != ".NET " + ExpectedVersion || GCSettings.IsServerGC ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new InvalidOperationException($"Expected workstation x64 .NET {ExpectedVersion}; found {actual}, " +
                $"{RuntimeInformation.ProcessArchitecture}, server GC: {GCSettings.IsServerGC}.");
    }

    public static Job Configure(Job job)
    {
        var runtime = TargetFramework == "net11.0"
            ? CoreRuntime.CreateForNewVersion(TargetFramework, ".NET 11.0")
            : CoreRuntime.Core10_0;
        var host = Environment.ProcessPath;
        var dotnet = string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase) ? host : null;
        var settings = new NetCoreAppSettings(TargetFramework, ExpectedVersion, runtime.Name, dotnet);
        var toolchain = CsProjCoreToolchain.From(settings);
        if (runtime.RuntimeMoniker == RuntimeMoniker.NotRecognized)
            toolchain = new Toolchain(toolchain.Name, toolchain.Generator, toolchain.Builder, toolchain.Executor);
        return job.WithRuntime(runtime).WithToolchain(toolchain).WithGcServer(false);
    }

    public static Dictionary<string, string?> PackageVersions()
    {
        using var packageLock = JsonDocument.Parse(File.ReadAllText(PackageLockPath));
        return packageLock.RootElement.GetProperty("dependencies").GetProperty(TargetFramework)
            .EnumerateObject().Where(package => package.Value.GetProperty("type").GetString() == "Direct")
            .ToDictionary(package => package.Name, package => package.Value.GetProperty("resolved").GetString());
    }
}
