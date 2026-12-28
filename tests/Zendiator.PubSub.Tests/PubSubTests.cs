using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.PubSub.Tests;

public sealed partial class PubSubTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(Action<ZendiatorPubSubOptions> configure) =>
        new ServiceCollection().AddZendiatorPubSub(configure)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

    [Fact]
    public async Task Topics_are_scoped_by_default_and_release_subscribers_on_scope_exit()
    {
        using var provider = Build(o => o.AddTopic<int>());
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var publisher = first.ServiceProvider.GetRequiredService<IPublisher<int>>();
        var subscriber = first.ServiceProvider.GetRequiredService<ISubscriber<int>>();
        var other = second.ServiceProvider.GetRequiredService<IPublisher<int>>();
        var messages = new List<int>();
        Assert.Throws<InvalidOperationException>(() => subscriber.Subscribe(messages.Add, replayLatest: true));
        var subscription = subscriber.Subscribe(messages.Add, static (in int value) => value > 0);
        await other.PublishAsync(1, Token);
        await publisher.PublishAsync(-1, Token);
        await publisher.PublishAsync(2, Token);
        Assert.Equal([2], messages);
        Assert.False(subscriber.TryGetLatest(out _));
        Assert.True(subscription.IsActive);

        first.Dispose();
        Assert.False(subscription.IsActive);
        Assert.Equal(0, subscriber.SubscriberCount);
        Assert.Throws<ObjectDisposedException>(() => subscriber.Subscribe(messages.Add));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await publisher.PublishAsync(3, Token));
        subscription.Dispose();
        default(PubSubSubscription).Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_options_take_precedence_and_singleton_subscriptions_belong_to_their_scope(bool discoverFirst)
    {
        var services = new ServiceCollection();
        static void Discover(ZendiatorPubSubOptions o) => o.AddTopic<int>().AddKeyedTopic<string, int>();
        if (discoverFirst)
            services.AddZendiatorPubSub(null, Discover);
        services.AddZendiatorPubSub(o =>
        {
            o.DefaultLifetime = ServiceLifetime.Singleton;
            o.AddTopic<int>(replayLatest: true);
        });
        if (!discoverFirst)
            services.AddZendiatorPubSub(null, Discover);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var publisher = Assert.Single(provider.GetServices<IPublisher<int>>());
        Assert.Same(publisher, scope.ServiceProvider.GetRequiredService<IPublisher<int>>());
        await publisher.PublishAsync(0, Token);
        var root = provider.GetRequiredService<ISubscriber<int>>();
        var child = scope.ServiceProvider.GetRequiredService<ISubscriber<int>>();
        var messages = new List<int>();
        using var permanent = root.Subscribe(messages.Add, static (in int i) => i > 0, replayLatest: true);
        var local = child.SubscribeAsync((i, _) =>
        {
            messages.Add(i);
            return default;
        }, static (in int i) => i == 0, replayLatest: true);
        Assert.Equal([0], messages);
        Assert.Equal(2, root.SubscriberCount);
        var keyed = provider.GetRequiredService<IPublisher<string, int>>();
        var byKey = scope.ServiceProvider.GetRequiredService<ISubscriber<string, int>>();
        var temporary = byKey.Subscribe("a", messages.Add);
        await keyed.PublishAsync("a", 1, Token);
        scope.Dispose();
        Assert.False(local.IsActive);
        Assert.False(temporary.IsActive);
        Assert.True(permanent.IsActive);
        Assert.Equal(1, root.SubscriberCount);
        Assert.Equal(0, byKey.TotalSubscriberCount);
        Assert.Throws<ObjectDisposedException>(() => child.Subscribe(messages.Add));
        using var replacement = root.Subscribe(i => messages.Add(-i));
        local.Dispose();
        await publisher.PublishAsync(2, Token);
        Assert.True(root.TryGetLatest(out var latest));
        Assert.Equal(2, latest);
        Assert.Equal([0, 1, 2, -2], messages);
    }

    [Fact]
    public async Task Transient_endpoints_share_only_their_own_scope_and_never_cross_the_sync_boundary()
    {
        using var provider = Build(o => o.AddTopic<int>(ServiceLifetime.Transient).AddSyncTopic<int>());
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var publisher = sp.GetRequiredService<IPublisher<int>>();
        var sync = sp.GetRequiredService<ISyncPublisher<int>>();
        var asyncSubscriber = sp.GetRequiredService<ISubscriber<int>>();
        var syncSubscriber = sp.GetRequiredService<ISyncSubscriber<int>>();
        Assert.NotSame(publisher, sp.GetRequiredService<IPublisher<int>>());
        Assert.NotSame(asyncSubscriber, sp.GetRequiredService<ISubscriber<int>>());
        var messages = new List<int>();
        using var first = asyncSubscriber.Subscribe(i => messages.Add(-i));
        using var second = syncSubscriber.Subscribe((in int i) => messages.Add(i));
        using var third = syncSubscriber.Subscribe(messages.Add);
        sync.Publish(1, Token);
        await publisher.PublishAsync(2, Token);
        Assert.Equal([1, 1, -2], messages);

        scope.Dispose();
        Assert.False(first.IsActive);
        Assert.False(second.IsActive);
        Assert.Throws<ObjectDisposedException>(() => sync.Publish(2, CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await publisher.PublishAsync(3, CancellationToken.None));
    }

    [Fact]
    public void Sync_keyed_replay_is_per_key_and_rolls_back_failed_initial_delivery()
    {
        using var provider = Build(o => o.AddSyncKeyedTopic<int, string>(ServiceLifetime.Singleton, replayLatest: true));
        var subscriber = provider.GetRequiredService<ISyncSubscriber<int, string>>();
        var publisher = provider.GetRequiredService<ISyncPublisher<int, string>>();
        publisher.Publish(4, "initial", Token);
        Assert.False(subscriber.TryGetLatest(3, out _));
        Assert.True(subscriber.TryGetLatest(4, out var latest));
        Assert.Equal("initial", latest);
        Assert.Throws<ArgumentException>(() => subscriber.Subscribe(4, (in string _) => throw new ArgumentException(), replayLatest: true));
        Assert.Equal(0, subscriber.TotalSubscriberCount);
        var messages = new List<string>();
        using var first = subscriber.Subscribe(4, messages.Add, replayLatest: true);
        using var second = subscriber.Subscribe(5, (in string s) => messages.Add(s));
        publisher.Publish(4, "next", Token);
        publisher.Publish(5, "other", Token);
        Assert.Equal(["initial", "next", "other"], messages);
        Assert.Equal(2, subscriber.TotalSubscriberCount);
        Assert.Equal(1, subscriber.GetSubscriberCount(4));
        provider.Dispose();
        Assert.Equal(0, subscriber.TotalSubscriberCount);
        Assert.False(first.IsActive);
        Assert.False(second.IsActive);
        Assert.Throws<ObjectDisposedException>(() => publisher.Publish(4, "closed", Token));
        Assert.Throws<ObjectDisposedException>(() => subscriber.Subscribe(6, messages.Add));
    }

    [Fact]
    public void Non_replaying_topics_release_temporary_keys_and_messages()
    {
        using var provider = Build(o => o.AddSyncKeyedTopic<object, object>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISyncSubscriber<object, object>>();
        var publisher = provider.GetRequiredService<ISyncPublisher<object, object>>();
        var (key, message) = PublishTemporaryKey(subscriber, publisher);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        Assert.False(key.IsAlive);
        Assert.False(message.IsAlive);
        Assert.Equal(0, subscriber.TotalSubscriberCount);
        GC.KeepAlive(provider);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference) PublishTemporaryKey(ISyncSubscriber<object, object> subscriber, ISyncPublisher<object, object> publisher)
    {
        var key = new object();
        var message = new object();
        using var active = subscriber.Subscribe(key, static (in object _) => { });
        publisher.Publish(key, message, Token);
        return (new(key), new(message));
    }

    [Theory]
    [InlineData(PublishStrategy.SequentialStopOnFirstError)]
    [InlineData(PublishStrategy.SequentialContinueAndAggregate)]
    [InlineData(PublishStrategy.ParallelWhenAll)]
    public async Task Strategy_controls_start_order_and_failure_aggregation(PublishStrategy strategy)
    {
        using var provider = Build(o =>
        {
            o.PublishStrategy = PublishStrategy.SequentialContinueAndAggregate;
            o.AddTopic<int>(ServiceLifetime.Singleton);
        });
        var subscriber = provider.GetRequiredService<ISubscriber<int>>();
        var publisher = provider.GetRequiredService<IPublisher<int>>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new InvalidOperationException();
        var second = new ArgumentException();
        var called = false;
        using var pending = subscriber.SubscribeAsync(async (_, token) =>
        {
            await release.Task.WaitAsync(token);
            throw first;
        });
        using var throws = subscriber.Subscribe(_ =>
        {
            called = true;
            throw second;
        });
        var publication = publisher.PublishAsync(0, Token, strategy == PublishStrategy.SequentialContinueAndAggregate ? null : strategy);
        Assert.Equal(strategy == PublishStrategy.ParallelWhenAll, called);
        release.SetResult();
        if (strategy == PublishStrategy.SequentialStopOnFirstError)
        {
            Assert.Same(first, await Assert.ThrowsAsync<InvalidOperationException>(async () => await publication));
            Assert.False(called);
        }
        else
        {
            var error = await Assert.ThrowsAsync<AggregateException>(async () => await publication);
            Assert.Equal(2, error.InnerExceptions.Count);
            Assert.Contains(first, error.InnerExceptions);
            Assert.Contains(second, error.InnerExceptions);
        }
    }

    [Fact]
    public void Sync_publications_fail_fast_on_cancellation_and_can_aggregate_failures()
    {
        using var provider = Build(o => o.AddSyncTopic<int>(ServiceLifetime.Singleton));
        var publisher = provider.GetRequiredService<ISyncPublisher<int>>();
        var subscriber = provider.GetRequiredService<ISyncSubscriber<int>>();
        Assert.Throws<ArgumentOutOfRangeException>(() => publisher.Publish(0, Token, (PublishStrategy)3));
        using var stop = new CancellationTokenSource();
        using (subscriber.Subscribe((in int _) => stop.Cancel()))
        using (subscriber.Subscribe((in int _) => throw new InvalidOperationException()))
        {
            var cancelled = Assert.Throws<OperationCanceledException>(() => publisher.Publish(1, stop.Token));
            Assert.Equal(stop.Token, cancelled.CancellationToken);
        }
        using var one = subscriber.Subscribe((in int _) => throw new InvalidOperationException());
        using var two = subscriber.Subscribe((in int _) => throw new ArgumentException());
        Assert.Throws<OperationCanceledException>(() => publisher.Publish(1, new CancellationToken(true)));
        Assert.Throws<InvalidOperationException>(() => publisher.Publish(1, Token));
        var error = Assert.Throws<AggregateException>(() => publisher.Publish(1, Token, PublishStrategy.ParallelWhenAll));
        Assert.IsType<InvalidOperationException>(error.InnerExceptions[0]);
        Assert.IsType<ArgumentException>(error.InnerExceptions[1]);
    }

    [Fact]
    public async Task Sequential_delivery_resumes_after_a_pending_callback_and_leaves_an_empty_topic_cancellable()
    {
        using var provider = Build(o => o.AddTopic<int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISubscriber<int>>();
        var publisher = provider.GetRequiredService<IPublisher<int>>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new List<int>();
        using (subscriber.SubscribeAsync((_, _) => new(release.Task), static (in int i) => i > 0))
        using (subscriber.Subscribe(log.Add))
        {
            var filtered = publisher.PublishAsync(-1, CancellationToken.None);
            Assert.True(filtered.IsCompletedSuccessfully);
            await filtered;
            var pending = publisher.PublishAsync(2, CancellationToken.None);
            Assert.False(pending.IsCompleted);
            Assert.Equal([-1], log);
            release.SetResult();
            await pending.AsTask().WaitAsync(Token);
            Assert.Equal([-1, 2], log);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await publisher.PublishAsync(3, new CancellationToken(true)));
        provider.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await publisher.PublishAsync(4, CancellationToken.None));
    }

    [Fact]
    public async Task Delayed_replay_failure_deactivates_the_subscription()
    {
        var detached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, observer) =>
        {
            if (instrument.Meter.Name == "Zendiator" && instrument.Name == "zendiator.pubsub.subscriptions")
                observer.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, change, _, _) =>
        {
            if (change < 0)
                detached.TrySetResult();
        });
        listener.Start();
        using var provider = Build(o =>
        {
            o.EnableTelemetry = true;
            o.AddTopic<int>(ServiceLifetime.Singleton, replayLatest: true);
        });
        var publisher = provider.GetRequiredService<IPublisher<int>>();
        var subscriber = provider.GetRequiredService<ISubscriber<int>>();
        await publisher.PublishAsync(1, Token);
        var replay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var active = subscriber.SubscribeAsync((_, _) => new ValueTask(replay.Task), replayLatest: true);
        Assert.True(active.IsActive);
        replay.SetException(new ArgumentException());
        await detached.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.False(active.IsActive);
        Assert.Equal(0, subscriber.SubscriberCount);
    }

    [Fact]
    public async Task Telemetry_counts_publications_and_active_subscribers_including_scope_cleanup()
    {
        var counts = new Dictionary<string, long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, observer) =>
        {
            if (instrument.Meter.Name == "Zendiator" && instrument.Name.StartsWith("zendiator.pubsub.", StringComparison.Ordinal))
                observer.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            counts[instrument.Name] = counts.GetValueOrDefault(instrument.Name) + value);
        listener.Start();
        var services = new ServiceCollection().AddZendiatorPubSub(o => o.AddTopic<int>(), o => o.EnableTelemetry = true);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IPublisher<int>>();
        var subscriber = scope.ServiceProvider.GetRequiredService<ISubscriber<int>>();
        await publisher.PublishAsync(0, Token);
        _ = subscriber.Subscribe(static _ => { });
        using var removed = subscriber.Subscribe(static _ => { });
        Assert.Equal(2, counts["zendiator.pubsub.subscriptions"]);
        removed.Dispose();
        await publisher.PublishAsync(1, Token);
        Assert.Equal(1, counts["zendiator.pubsub.subscriptions"]);
        scope.Dispose();
        Assert.Equal(0, counts["zendiator.pubsub.subscriptions"]);
        Assert.Equal(2, counts["zendiator.pubsub.published"]);
    }
}
