using System.Security.Cryptography;
using System.Text.Json;
using Zendiator;

namespace Competitive;

internal static class ChildEvidence
{
    private static int registered;

    private static long? Affinity(bool apply)
    {
        if (Environment.GetEnvironmentVariable("ZendiatorBenchmarkAffinity") is not { } mask)
            return null;
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            if (apply)
            {
                process.ProcessorAffinity = checked((nint)long.Parse(mask, System.Globalization.CultureInfo.InvariantCulture));
                process.Refresh();
            }
            return process.ProcessorAffinity.ToInt64();
        }
        throw new PlatformNotSupportedException("Benchmark affinity requires Windows or Linux.");
    }

    public static void Record(object benchmark, string scenario, string lifetime) => Record(benchmark);

    public static void Record(object benchmark)
    {
        var type = benchmark.GetType();
        // BDN runs a generated subclass; bind evidence to the declared workload type.
        while (type.Assembly != typeof(ChildEvidence).Assembly)
            type = type.BaseType ?? throw new InvalidOperationException("Benchmark workload type was not found.");
        Record(type.Name, type.GetProperty("Lifetime")?.GetValue(benchmark) as string ?? "Default");
    }

    public static void Record(string scenario, string lifetime)
    {
        if (Environment.GetEnvironmentVariable("COLD_CAPTURE_CHILD") != "1")
            return;
        if (Interlocked.CompareExchange(ref registered, 1, 0) != 0)
            throw new InvalidOperationException("Expected one child setup evidence per process");
        var directory = Environment.GetEnvironmentVariable("COLD_EVIDENCE_DIR")
            ?? throw new InvalidOperationException("COLD_EVIDENCE_DIR is required for child evidence");
        Directory.CreateDirectory(directory);
        var runtimeHash = ArtifactEvidence.Hash(typeof(ZendiatorRuntime).Assembly.Location);
        var file = Path.Combine(directory, $"child-{Environment.ProcessId}-{scenario}-{lifetime}-{Guid.NewGuid():N}.json");
        var processIdentity = ArtifactEvidence.ProcessIdentity();
        var runtime = ArtifactEvidence.Runtime();
        ArtifactEvidence.Write(file, new
        {
            pid = Environment.ProcessId,
            startedUtc = DateTimeOffset.UtcNow,
            scenario,
            lifetime,
            processIdentity,
            phase = "global-setup",
            processorAffinity = Affinity(true),
            runtime = runtime.Framework,
            runtimeEvidence = runtime,
            assemblies = ArtifactEvidence.Assemblies()
        });
        var initialSha = ArtifactEvidence.Hash(file);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            var finalPath = Path.Combine(directory, $"loaded-final-{Environment.ProcessId}.json");
            try
            {
                // The process has completed workload/cleanup; do not claim setup's partial map is final.
                var finalRuntime = ArtifactEvidence.Runtime();
                ArtifactEvidence.Write(finalPath, new
                {
                    schemaVersion = 1,
                    pid = Environment.ProcessId,
                    capturedUtc = DateTimeOffset.UtcNow,
                    scenario,
                    lifetime,
                    processIdentity,
                    phase = "process-exit-after-workload",
                    processorAffinity = Affinity(false),
                    initialEvidenceSha256 = initialSha,
                    runtime = finalRuntime.Framework,
                    runtimeEvidence = finalRuntime,
                    assemblies = ArtifactEvidence.Assemblies(),
                    scope = "All currently loaded, file-backed managed assemblies; dynamic/native code is outside this map"
                });
            }
            catch (Exception error)
            {
                // The driver rejects a failed/missing final capture; do not silently reuse setup evidence.
                try
                {
                    ArtifactEvidence.Write(finalPath, new
                    {
                        schemaVersion = 1,
                        pid = Environment.ProcessId,
                        phase = "capture-failed",
                        error = error.ToString()
                    });
                }
                catch
                {
                    Console.Error.WriteLine("Final child assembly capture failed");
                }
            }
        };
        var expected = Environment.GetEnvironmentVariable("COLD_EXPECT_Z_SHA");
        if (expected != "SKIP" && !StringComparer.OrdinalIgnoreCase.Equals(runtimeHash, expected))
            throw new InvalidOperationException($"Wrong Zendiator runtime in benchmark child: {runtimeHash} != {expected}. Evidence: {file}");
    }
}
