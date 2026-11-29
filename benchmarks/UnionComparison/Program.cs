using BenchmarkDotNet.Configs;
using BenchmarkDotNet.ConsoleArguments;
using BenchmarkDotNet.ConsoleArguments.ListBenchmarks;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Running;
using UnionComparison;

UnionBenchmarks.Preflight();

var net11Job = BenchmarkJob.WithRuntime(Job.Default, "net11.0", "11.0.0")
    .WithEnvironmentVariable("DOTNET_ROLL_FORWARD", "Disable")
    .AsMutator();
var config = DefaultConfig.Instance.AddJob(net11Job).AddExporter(JsonExporter.Full)
    .WithOptions(ConfigOptions.DisableParallelBuild);

var parseLog = new AccumulationLogger();
var (parsed, argumentConfig, options) = ConfigParser.Parse(args, parseLog, config);
if (!parsed)
{
    var output = parseLog.GetLog();
    ConsoleLogger.Default.Write(LogKind.Info, output);
    return IsHelpOrVersion(output) ? 0 : 1;
}

var switcher = BenchmarkSwitcher.FromTypes([typeof(UnionBenchmarks)]);
if (options.PrintInformation)
{
    switcher.Run(["--info"], config);
    return 0;
}
if (options.ListBenchmarkCaseMode != ListBenchmarkCaseMode.Disabled)
{
    switcher.Run(["--list", options.ListBenchmarkCaseMode.ToString()], ManualConfig.Union(config, argumentConfig));
    return 0;
}

var summaries = switcher.Run(args, config).ToArray();
return summaries.Length > 0 && summaries.All(summary => !summary.HasCriticalValidationErrors &&
    summary.Reports.Length > 0 && summary.Reports.All(report => report.Success)) ? 0 : 1;

static bool IsHelpOrVersion(string output)
{
    foreach (var option in new[] { "--help", "--version" })
    {
        var logger = new AccumulationLogger();
        ConfigParser.Parse([option], logger);
        if (logger.GetLog() == output)
            return true;
    }

    return false;
}
