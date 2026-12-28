#if !BASELINE
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.PubSub;

namespace Probes21;

internal static class PubSubChecks
{
    internal static void Run(Measurements measurements)
    {
        var services = new ServiceCollection();
        services.AddZendiatorPubSub(o => o.AddTopic<int>().AddSyncTopic<int>()
            .AddKeyedTopic<string, int>().AddKeyedTopic<int, int>());
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var publisher = sp.GetRequiredService<IPublisher<int>>();
        var subscriber = sp.GetRequiredService<ISubscriber<int>>();
        var sync = sp.GetRequiredService<ISyncPublisher<int>>();
        var listeners = sp.GetRequiredService<ISyncSubscriber<int>>();
        var received = 0;
        Action<int> handle = message => received += message;
        Func<int, CancellationToken, ValueTask> handleAsync = (message, _) =>
        {
            received += message;
            return default;
        };

        if (subscriber.SubscriberCount != 0 || listeners.SubscriberCount != 0)
            throw new InvalidOperationException("Expected empty topics.");
        measurements.Run("pubsub-empty", 40_000_000, 0, n =>
        {
            for (var i = 0; i < n; i++)
                publisher.PublishAsync(1).GetAwaiter().GetResult();
            return received;
        });
        measurements.Run("pubsub-empty-sync", 40_000_000, 0, n =>
        {
            for (var i = 0; i < n; i++)
                sync.Publish(1);
            return received;
        });

        foreach (var initial in new[] { 16, 64 })
        {
            var subscriptions = new PubSubSubscription[initial];
            for (var i = 0; i < initial; ++i)
                subscriptions[i] = subscriber.SubscribeAsync(handleAsync);
            if (initial == 64)
                for (var i = 0; i < initial; ++i)
                    if (i % 4 != 0)
                        subscriptions[i].Dispose();
            if (subscriber.SubscriberCount != 16)
                throw new InvalidOperationException("Expected sixteen active subscriptions.");
            measurements.Run(initial == 16 ? "pubsub-16" : "pubsub-16-after-removal", 2_000_000, 16, n =>
            {
                received = 0;
                for (var i = 0; i < n; i++)
                    publisher.PublishAsync(1).GetAwaiter().GetResult();
                return received;
            });
            foreach (var subscription in subscriptions)
                subscription.Dispose();
        }

        measurements.Run("pubsub-churn", 1_000_000, 1, n =>
        {
            received = 0;
            for (var i = 0; i < n; i++)
            {
                using var subscription = subscriber.Subscribe(handle);
                publisher.PublishAsync(1).GetAwaiter().GetResult();
            }
            return received;
        });
        measurements.Run("pubsub-churn-sync", 1_000_000, 1, n =>
        {
            received = 0;
            for (var i = 0; i < n; i++)
            {
                using var subscription = listeners.Subscribe(handle);
                sync.Publish(1);
            }
            return received;
        });
        if (subscriber.SubscriberCount != 0 || listeners.SubscriberCount != 0)
            throw new InvalidOperationException("Leaked subscriptions.");
        Keyed("pubsub-key-string", "job");
        Keyed("pubsub-key-int", 42);

        void Keyed<TKey>(string name, TKey key) where TKey : notnull
        {
            var target = sp.GetRequiredService<IPublisher<TKey, int>>();
            var source = sp.GetRequiredService<ISubscriber<TKey, int>>();
            var subscriptions = new PubSubSubscription[4];
            for (var i = 0; i < subscriptions.Length; ++i)
                subscriptions[i] = source.Subscribe(key, handle);
            measurements.Run(name, 2_000_000, 4, n =>
            {
                received = 0;
                for (var i = 0; i < n; i++)
                    target.PublishAsync(key, 1).GetAwaiter().GetResult();
                return received;
            });
            foreach (var subscription in subscriptions)
                subscription.Dispose();
        }
    }
}
#endif
