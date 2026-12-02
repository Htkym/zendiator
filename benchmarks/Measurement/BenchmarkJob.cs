using BenchmarkDotNet.Characteristics;
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using BenchmarkDotNet.Validators;
using System.ComponentModel;
using System.Diagnostics;

internal static class BenchmarkJob
{
    public static Job WithRuntime(Job job, string targetFramework, string runtimeVersion)
    {
        var isNet11 = targetFramework == "net11.0";
        var runtime = isNet11 ? CoreRuntime.CreateForNewVersion(targetFramework, ".NET 11.0") : CoreRuntime.Core10_0;
        var host = Environment.ProcessPath;
        var dotnet = string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase) ? host : null;
        var toolchain = CsProjCoreToolchain.From(new NetCoreAppSettings(targetFramework, runtimeVersion, runtime.Name, dotnet));
        if (isNet11)
            toolchain = new Net11Toolchain(toolchain, dotnet);
        return job.WithRuntime(runtime).WithToolchain(toolchain).WithGcServer(false);
    }

    private sealed class Net11Toolchain(IToolchain csproj, string? dotnet)
        : Toolchain(csproj.Name, csproj.Generator, csproj.Builder, csproj.Executor)
    {
        public override IEnumerable<ValidationError> Validate(BenchmarkCase benchmark, IResolver resolver)
        {
            var supportedSdkCase = BenchmarkCase.Create(benchmark.Descriptor, benchmark.Job.WithRuntime(CoreRuntime.Core10_0),
                benchmark.Parameters, benchmark.Config);
            foreach (var error in csproj.Validate(supportedSdkCase, resolver))
            {
                var message = error.Message.Replace(supportedSdkCase.DisplayInfo, benchmark.DisplayInfo, StringComparison.Ordinal);
                yield return new ValidationError(error.IsCritical, message, benchmark);
                if (error.IsCritical)
                    yield break;
            }

            var selectedSdk = GetSelectedSdk();
            if (!Version.TryParse(selectedSdk, out var sdk) || sdk.Major != 11 || sdk.Minor != 0)
                yield return new ValidationError(true, "The benchmark toolchain requires a selected .NET 11.0 SDK. " +
                    $"dotnet --version: {selectedSdk ?? "unavailable"}.", benchmark);
        }

        private string? GetSelectedSdk()
        {
            var start = new ProcessStartInfo(dotnet ?? "dotnet", "--version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var process = new Process { StartInfo = start };
            try
            {
                process.Start();
            }
            catch (Win32Exception)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(30_000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult().Trim() : null;
        }
    }
}
