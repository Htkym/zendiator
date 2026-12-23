using BenchmarkDotNet.Characteristics;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Running;
using Perfolizer.Horology;
using BenchmarkDotNet.Jobs;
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
        ? "packages.net11.0.lock.json"
        : Path.Combine(".", "packages.lock.json");
    private static string? SelectedRuntime => Environment.GetEnvironmentVariable("ZendiatorBenchmarkRuntime");
    private static string ExpectedVersion => SelectedRuntime
        ?? (TargetFramework == "net11.0" ? "11.0.0" : "10.0.14");

    public static void Verify(bool validateOnly = false)
    {
        var actual = RuntimeInformation.FrameworkDescription;
        var expected = validateOnly && SelectedRuntime is null ? $"{TargetFramework[3..]}.{Environment.Version.Build}" : ExpectedVersion;
        if (actual != ".NET " + expected || GCSettings.IsServerGC ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new InvalidOperationException($"Expected workstation x64 .NET {expected}; found {actual}, " +
                $"{RuntimeInformation.ProcessArchitecture}, server GC: {GCSettings.IsServerGC}.");
    }

    public static Job Configure(Job job) => BenchmarkJob.WithRuntime(job, TargetFramework, ExpectedVersion);

    public static Dictionary<string, string?> PackageVersions()
    {
        using var packageLock = JsonDocument.Parse(File.ReadAllText(PackageLockPath));
        return packageLock.RootElement.GetProperty("dependencies").GetProperty(TargetFramework)
            .EnumerateObject().Where(package => package.Value.GetProperty("type").GetString() == "Direct")
            .ToDictionary(package => package.Name, package => package.Value.GetProperty("resolved").GetString());
    }

    public static void BuildPairedMatrix(string matrixFile, string output)
    {
        Verify();
        var job = Configure(Job.Default.WithId("Paired").WithWarmupCount(10).WithIterationCount(12)
            .WithLaunchCount(1).WithIterationTime(TimeInterval.FromMilliseconds(125)));
        var config = DefaultConfig.Instance.AddJob(job)
            .WithOptions(ConfigOptions.KeepBenchmarkFiles | ConfigOptions.DisableParallelBuild);
        var selection = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(matrixFile))!;
        var types = typeof(MeasurementRuntime).Assembly.GetTypes();
        var cases = selection.Select((row, index) =>
        {
            var type = types.Single(t => t.Name == row.GetProperty("Type").GetString());
            var info = BenchmarkConverter.TypeToBenchmarks(type, config);
            var parameters = row.EnumerateObject().Where(p => p.Name is not ("Type" or "Method" or "Project")).ToArray();
            var benchmark = info.BenchmarksCases.Single(b =>
                b.Descriptor.WorkloadMethod.Name == row.GetProperty("Method").GetString()
                && b.Parameters.Count == parameters.Length && b.Parameters.Items.All(p =>
                    JsonElement.DeepEquals(row.GetProperty(p.Name), JsonSerializer.SerializeToElement(p.Value))));
            return new BenchmarkBuildInfo(benchmark, info.Config, index);
        }).ToArray();
        var resolver = new CompositeResolver(EnvironmentResolver.Instance, InfrastructureResolver.Instance,
            GcResolver.Instance, EngineResolver.Instance);
        var partition = new BuildPartition(cases, resolver);
        var toolchain = job.Infrastructure.Toolchain;
        foreach (var entry in cases)
            foreach (var error in toolchain.Validate(entry.BenchmarkCase, resolver))
                if (error.IsCritical)
                    throw new InvalidOperationException(error.Message);
        var generated = toolchain.Generator.GenerateProject(partition, ConsoleLogger.Default, output);
        if (!generated.IsGenerateSuccess)
            throw generated.GenerateException;
        var build = toolchain.Builder.Build(generated, partition, ConsoleLogger.Default);
        if (!build.IsBuildSuccess)
            throw new InvalidOperationException(build.ErrorMessage);
        ArtifactEvidence.Write(Path.Combine(output, "host.json"), new
        {
            executable = build.ArtifactsPaths.ExecutablePath,
            source = build.ArtifactsPaths.ProgramCodePath,
            cases = cases.Select(entry => new
            {
                id = entry.Id.Value,
                type = entry.BenchmarkCase.Descriptor.Type.Name,
                method = entry.BenchmarkCase.Descriptor.WorkloadMethod.Name,
                parameters = entry.BenchmarkCase.Parameters.Items.ToDictionary(p => p.Name, p => p.Value),
                display = entry.BenchmarkCase.DisplayInfo
            })
        });
    }
}
