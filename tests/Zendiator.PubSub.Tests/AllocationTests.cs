using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.PubSub.Tests;

public sealed partial class PubSubTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Warm_publish_and_single_subscriber_turnover_allocate_nothing(bool cancellable)
    {
        using var provider = Build(o => o.AddTopic<int>().AddKeyedTopic<string, int>().AddKeyedTopic<int, int>());
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var subscriber = sp.GetRequiredService<ISubscriber<int>>();
        var publisher = sp.GetRequiredService<IPublisher<int>>();
        var visits = 0;
        var token = cancellable ? Token : CancellationToken.None;
        ValueTask Deliver(int value, CancellationToken _)
        {
            visits += value;
            return default;
        }
        Func<int, CancellationToken, ValueTask> callback = Deliver;
        void Publish() => publisher.PublishAsync(1, token).GetAwaiter().GetResult();
        void PublishDefault() => publisher.PublishAsync(1).GetAwaiter().GetResult();
        Measure(PublishDefault, 0);
        Measure(Publish, 0);
        Measure(() =>
        {
            using var active = subscriber.SubscribeAsync(callback);
            Publish();
        }, 1);

        var subscriptions = new PubSubSubscription[64];
        for (var i = 0; i < subscriptions.Length; i++)
        {
            subscriptions[i] = subscriber.SubscribeAsync(callback);
            if (i == 0 || i == 15)
                Measure(Publish, i + 1);
        }
        for (var i = 0; i < subscriptions.Length; i++)
            if ((i & 3) != 0)
                subscriptions[i].Dispose();
        Assert.Equal(16, subscriber.SubscriberCount);
        Measure(PublishDefault, 16);
        Measure(Publish, 16);
        foreach (var strategy in new[] { PublishStrategy.SequentialContinueAndAggregate, PublishStrategy.ParallelWhenAll })
            Measure(() => publisher.PublishAsync(1, token, strategy).GetAwaiter().GetResult(), 16);

        var byName = sp.GetRequiredService<ISubscriber<string, int>>();
        var byId = sp.GetRequiredService<ISubscriber<int, int>>();
        var names = sp.GetRequiredService<IPublisher<string, int>>();
        var ids = sp.GetRequiredService<IPublisher<int, int>>();
        for (var i = 0; i < 4; i++)
        {
            _ = byName.SubscribeAsync("topic", callback);
            _ = byId.SubscribeAsync(42, callback);
        }
        Measure(() => names.PublishAsync("topic", 1, token).GetAwaiter().GetResult(), 4);
        Measure(() => ids.PublishAsync(42, 1, token).GetAwaiter().GetResult(), 4);

        void Measure(Action operation, int expected)
        {
            const int iterations = 4096;
            for (var i = 0; i < iterations; i++)
                operation();
            visits = 0;
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < iterations; i++)
                operation();
            var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Equal(iterations * expected, visits);
            Assert.Equal(0, bytes);
        }
    }
}
