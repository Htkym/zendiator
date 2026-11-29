using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using UnionComparison;

UnionBenchmarks.Preflight();

var net11Job = BenchmarkJob.WithRuntime(Job.Default, "net11.0", "11.0.0")
    .WithEnvironmentVariable("DOTNET_ROLL_FORWARD", "Disable")
    .AsMutator();
var config = DefaultConfig.Instance.AddJob(net11Job).AddExporter(JsonExporter.Full)
    .WithOptions(ConfigOptions.DisableParallelBuild);
var summaries = BenchmarkSwitcher.FromTypes([typeof(UnionBenchmarks)]).Run(args, config).ToArray();
if (args.Any(arg => arg is "--help" or "--list" or "--info"))
    return 0;
return summaries.Length > 0 && summaries.All(summary => !summary.HasCriticalValidationErrors &&
    summary.Reports.Length > 0 && summary.Reports.All(report => report.Success)) ? 0 : 1;
