using System.Diagnostics.Metrics;

namespace Zendiator.PubSub;

internal static class PubSubTelemetry
{
    private static readonly Meter Meter = new(ZendiatorTelemetry.Name);
    internal static readonly UpDownCounter<long> Subscriptions = Meter.CreateUpDownCounter<long>("zendiator.pubsub.subscriptions");
    internal static readonly Counter<long> Published = Meter.CreateCounter<long>("zendiator.pubsub.published");
}
