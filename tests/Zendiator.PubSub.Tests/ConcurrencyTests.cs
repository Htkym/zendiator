using CsCheck;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.PubSub.Tests;

public sealed partial class PubSubTests
{
    [Fact]
    public void Nested_publication_sees_the_new_subscriber_and_old_snapshots_and_handles_skip_it()
    {
        using var provider = Build(o => o.AddSyncTopic<int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISyncSubscriber<int>>();
        var publisher = provider.GetRequiredService<ISyncPublisher<int>>();
        var log = new List<string>();
        PubSubSubscription original = default;
        PubSubSubscription replacement = default;
        using var first = subscriber.Subscribe((in int value) =>
        {
            log.Add($"first:{value}");
            if (value == 1)
            {
                original.Dispose();
                replacement = subscriber.Subscribe((in int i) => log.Add($"new:{i}"));
                publisher.Publish(2, Token);
            }
        });
        original = subscriber.Subscribe((in int value) => log.Add($"removed:{value}"));
        var stale = original;
        publisher.Publish(1, Token);
        Assert.Equal(["first:1", "first:2", "new:2"], log);
        Assert.Equal(stale, original);
        Assert.NotEqual(stale, replacement);
        stale.Dispose();
        Assert.False(stale.IsActive);
        Assert.True(replacement.IsActive);
        replacement.Dispose();
    }

    private readonly record struct Update(long Number, object Source);

    [Fact]
    public async Task A_suspended_broadcast_cannot_deliver_to_a_replacement_in_the_same_slot()
    {
        await Check(1, 2);
        await Check(new Update(1, new object()), new Update(2, new object()));

        static async Task Check<T>(T initial, T next)
        {
            using var provider = Build(o => o.AddTopic<T>(ServiceLifetime.Singleton));
            var subscriber = provider.GetRequiredService<ISubscriber<T>>();
            var publisher = provider.GetRequiredService<IPublisher<T>>();
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var log = new List<T>();
            using var first = subscriber.SubscribeAsync((_, _) => new(resume.Task));
            var previous = subscriber.Subscribe(log.Add);
            var pending = publisher.PublishAsync(initial, CancellationToken.None);
            Assert.False(pending.IsCompleted);
            previous.Dispose();
            using var replacement = subscriber.Subscribe(log.Add);
            resume.SetResult();
            await pending.AsTask().WaitAsync(Token);
            Assert.Empty(log);
            await publisher.PublishAsync(next, CancellationToken.None);
            Assert.Equal([next], log);
        }
    }

    [Fact]
    public void Removing_a_subscription_from_its_filter_prevents_delivery_after_pool_reuse()
    {
        using var provider = Build(o => o.AddSyncTopic<int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISyncSubscriber<int>>();
        var publisher = provider.GetRequiredService<ISyncPublisher<int>>();
        var log = new List<int>();
        PubSubSubscription subscription = default;
        subscription = subscriber.Subscribe(log.Add, (in int _) =>
        {
            subscription.Dispose();
            subscription = subscriber.Subscribe(i => log.Add(-i));
            return true;
        });
        publisher.Publish(1, Token);
        publisher.Publish(2, Token);
        Assert.Equal([-2], log);
        subscription.Dispose();
    }

    [Fact]
    public async Task A_callback_can_wait_for_concurrent_subscriber_mutation()
    {
        using var provider = Build(o => o.AddSyncKeyedTopic<string, int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISyncSubscriber<string, int>>();
        var publisher = provider.GetRequiredService<ISyncPublisher<string, int>>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var handle = subscriber.Subscribe("key", (in int _) =>
        {
            entered.SetResult();
            release.Wait(Token);
        });
        var publication = Task.Run(() => publisher.Publish("key", 1, Token), Token);
        await entered.Task.WaitAsync(Token);
        try
        {
            await Task.Run(() =>
            {
                handle.Dispose();
                using var replacement = subscriber.Subscribe("key", static (in int _) => { });
                Assert.Equal(1, subscriber.GetSubscriberCount("key"));
            }, Token).WaitAsync(TimeSpan.FromSeconds(10), Token);
        }
        finally
        {
            release.Set();
        }
        await publication;
        Assert.Equal(0, subscriber.TotalSubscriberCount);
    }

    [Fact]
    public async Task Concurrent_publish_snapshots_match_live_scope_membership_after_unsubscribe_and_scope_disposal()
    {
        var token = Token;
        await Gen.Select(Gen.Int[1, 10], Gen.Int[0, 1023], Gen.Bool).SampleAsync(async (size, removed, dispose) =>
        {
            using var provider = Build(o => o.AddTopic<int>(ServiceLifetime.Singleton));
            var root = provider.GetRequiredService<ISubscriber<int>>();
            var publisher = provider.GetRequiredService<IPublisher<int>>();
            using var scope = provider.CreateScope();
            var child = scope.ServiceProvider.GetRequiredService<ISubscriber<int>>();
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var pause = root.SubscribeAsync((_, _) => new ValueTask(resume.Task));
            var counts = new int[size];
            var leases = Enumerable.Range(0, size).Select(i => child.Subscribe(_ => Interlocked.Increment(ref counts[i]))).ToArray();
            var a = publisher.PublishAsync(1, token);
            var b = publisher.PublishAsync(2, token);
            Assert.False(a.IsCompleted || b.IsCompleted);
            PubSubSubscription concurrent = default;
            var visits = 0;
            await Task.WhenAll(Task.Run(() =>
            {
                for (var i = 0; i < size; i++)
                    if ((removed & 1 << i) != 0)
                        leases[i].Dispose();
            }, token), Task.Run(() =>
            {
                if (dispose)
                    scope.Dispose();
            }, token), Task.Run(() =>
            {
                try
                {
                    concurrent = child.Subscribe(_ => Interlocked.Increment(ref visits));
                }
                catch (ObjectDisposedException) when (dispose)
                {
                }
            }, token));
            Assert.Equal(!dispose, concurrent.IsActive);
            using var later = root.Subscribe(_ => Interlocked.Increment(ref visits));
            resume.SetResult();
            await a;
            await b;
            Assert.Equal(0, visits);
            for (var i = 0; i < size; i++)
            {
                var active = !dispose && (removed & 1 << i) == 0;
                Assert.Equal(active, leases[i].IsActive);
                Assert.Equal(active ? 2 : 0, counts[i]);
            }
            scope.Dispose();
            Assert.Equal(2, root.SubscriberCount);
            await publisher.PublishAsync(3, token);
            Assert.Equal(1, visits);
            later.Dispose();
            pause.Dispose();
            Assert.Equal(0, root.SubscriberCount);
        }, iter: 256);
    }
}
