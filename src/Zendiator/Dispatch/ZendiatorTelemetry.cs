using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Zendiator;

public static class ZendiatorTelemetry
{
    public const string Name = "Zendiator";
    private static readonly ActivitySource Activities = new(Name);
    private static readonly Meter Meter = new(Name);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("zendiator.request.duration", "s");
    private static readonly Action<ILogger, string, double, Exception?> Completed =
        LoggerMessage.Define<string, double>(LogLevel.Debug, new EventId(1, "Dispatch"),
            "{Route} completed in {ElapsedSeconds} s");

    public readonly struct Measurement : IDisposable
    {
        private readonly Activity? _activity;
        private readonly string? _route;
        private readonly long _start;
        private readonly ILogger? _logger;

        internal Measurement(string route, ILogger? logger)
        {
            _route = route;
            _logger = logger;
            _start = Stopwatch.GetTimestamp();
            _activity = Activities.StartActivity(route);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            if (_route != null)
                Finish(_route);
        }

        private void Finish(string route)
        {
            _activity?.Dispose();
            var seconds = Stopwatch.GetElapsedTime(_start).TotalSeconds;
            Duration.Record(seconds, new KeyValuePair<string, object?>("zendiator.route", route));
            if (_logger != null)
                Completed(_logger, route, seconds, null);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Enabled(ILogger? logger) =>
        Activities.HasListeners() || Duration.Enabled || logger?.IsEnabled(LogLevel.Debug) == true;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Measurement Start(string route, ILogger? logger) =>
        Enabled(logger) ? new(route, logger) : default;
}
