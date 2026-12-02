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

var parseLog = new LogCapture();
(bool Parsed, IConfig Config, CommandLineOptions Options) parseResult;
try
{
    parseResult = ConfigParser.Parse(args, parseLog, config);
}
catch when (HasArgumentErrors(parseLog))
{
    PrintArgumentDiagnostics(parseLog);
    return 1;
}

var (parsed, argumentConfig, options) = parseResult;
var hasArgumentErrors = HasArgumentErrors(parseLog);
if (!parsed || hasArgumentErrors)
{
    PrintArgumentDiagnostics(parseLog);
    return !hasArgumentErrors && IsHelpOrVersion(parseLog.CapturedOutput) ? 0 : 1;
}

var switcher = BenchmarkSwitcher.FromTypes([typeof(UnionBenchmarks)]);
if (options.PrintInformation || options.ListBenchmarkCaseMode != ListBenchmarkCaseMode.Disabled)
{
    PrintArgumentDiagnostics(parseLog);
    if (options.PrintInformation)
        switcher.Run(["--info"], config);
    else
        switcher.Run(["--list", options.ListBenchmarkCaseMode.ToString()], ManualConfig.Union(config, argumentConfig));
    return 0;
}

var summaries = switcher.Run(args, config).ToArray();
return summaries.Length > 0 && summaries.All(summary => !summary.HasCriticalValidationErrors &&
    summary.Reports.Length > 0 && summary.Reports.All(report => report.Success)) ? 0 : 1;

static bool HasArgumentErrors(LogCapture log) => log.CapturedOutput.Any(line => line.Kind == LogKind.Error);

static void PrintArgumentDiagnostics(LogCapture log)
{
    foreach (var line in log.CapturedOutput)
        ConsoleLogger.Default.Write(line.Kind, line.Text);
}

static bool IsHelpOrVersion(IReadOnlyList<OutputLine> output)
{
    foreach (var option in new[] { "--help", "--version" })
    {
        var logger = new LogCapture();
        ConfigParser.Parse([option], logger);
        if (logger.CapturedOutput.SequenceEqual(output))
            return true;
    }

    return false;
}
