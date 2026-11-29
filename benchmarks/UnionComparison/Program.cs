using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using UnionComparison;

UnionBenchmarks.Preflight();

var csproj = CsProjCoreToolchain.From(new NetCoreAppSettings("net11.0", "11.0.0", ".NET 11.0"));
var net11Toolchain = new Toolchain(csproj.Name, csproj.Generator, csproj.Builder, csproj.Executor);
var net11Job = Job.Default.WithToolchain(net11Toolchain)
    .WithEnvironmentVariable("DOTNET_ROLL_FORWARD", "Disable")
    .AsMutator();
var config = DefaultConfig.Instance.AddJob(net11Job).AddExporter(JsonExporter.Full)
    .WithOptions(ConfigOptions.DisableParallelBuild);
var summaries = BenchmarkSwitcher.FromTypes([typeof(UnionBenchmarks)]).Run(args, config);
return summaries.Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)) ? 1 : 0;
