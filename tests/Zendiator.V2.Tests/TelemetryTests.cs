using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Zendiator;

namespace Routes;

public sealed class Diagnostics;

public sealed class TelemetryTests
{
    [Fact]
    public async Task A_listener_added_after_resolution_enables_traces_metrics_and_structured_logging()
    {
        var logs = new Records();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(logs);
        services.AddZendiator<Diagnostics>(c =>
        {
            c.AddHandler<Double>();
            c.UseOpenTelemetry();
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var mediator = provider.GetRequiredService<Generated.Diagnostics.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        var times = new List<double>();
        using var meters = new MeterListener();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Zendiator" && instrument.Name == "zendiator.request.duration")
                listener.EnableMeasurementEvents(instrument);
        };
        meters.SetMeasurementEventCallback<double>((_, duration, tags, _) =>
        {
            if (tags.Length == 1 && tags[0].Key == "zendiator.route" && Equals(tags[0].Value, "Zendiator.Query"))
                times.Add(duration);
        });
        meters.Start();
        var activities = new List<string>();
        using (var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Zendiator",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => activities.Add(a.OperationName)
        })
        {
            ActivitySource.AddActivityListener(listener);
            Assert.Equal(42, mediator.Send(new Query(21), token));
            Assert.Equal(42, await mediator.SendAsync(new Query(21), token));
        }
        Assert.Equal(2, mediator.Send(new Query(1), token));
        Assert.Equal(["Zendiator.Query", "Zendiator.Query"], activities);
        Assert.Equal(activities, logs.Routes);
        Assert.Equal(2, times.Count);
        Assert.All(times, duration => Assert.True(duration >= 0));
    }

    private sealed class Records : ILoggerFactory, ILogger
    {
        public List<string> Routes { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
        public void Dispose()
        {
        }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Debug;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(state);
            Routes.Add(Assert.IsType<string>(fields.Single(pair => pair.Key == "Route").Value));
            Assert.IsType<double>(fields.Single(pair => pair.Key == "ElapsedSeconds").Value);
        }
    }
}
