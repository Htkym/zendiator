using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.PubSub.Tests;

public sealed partial class PubSubTests
{
    [Fact]
    public async Task Each_enumerator_subscribes_immediately_and_replays_only_matching_keys_and_messages()
    {
        using var provider = Build(o => o.AddKeyedTopic<int, string>(ServiceLifetime.Singleton, replayLatest: true));
        var subscriber = provider.GetRequiredService<ISubscriber<int, string>>();
        var publisher = provider.GetRequiredService<IPublisher<int, string>>();
        await publisher.PublishAsync(7, "latest", Token);
        var stream = subscriber.StreamAsync(7, new(ReplayLatest: true), static (in string s) => s.Length > 1, Token);
        Assert.Equal(0, subscriber.TotalSubscriberCount);
        await using var first = stream.GetAsyncEnumerator(Token);
        await using var second = stream.GetAsyncEnumerator(Token);
        Assert.Equal(2, subscriber.GetSubscriberCount(7));
        await publisher.PublishAsync(8, "other", Token);
        await publisher.PublishAsync(7, "x", Token);
        await publisher.PublishAsync(7, "next", Token);
        foreach (var reader in new[] { first, second })
        {
            Assert.True(await reader.MoveNextAsync());
            Assert.Equal("latest", reader.Current);
            Assert.True(await reader.MoveNextAsync());
            Assert.Equal("next", reader.Current);
        }
        await first.DisposeAsync();
        Assert.Equal(1, subscriber.TotalSubscriberCount);
        await foreach (var item in stream.WithCancellation(Token))
        {
            Assert.Equal("next", item);
            break;
        }
        Assert.Equal(1, subscriber.TotalSubscriberCount);
        await second.DisposeAsync();
        Assert.Equal(0, subscriber.TotalSubscriberCount);
        Assert.True(subscriber.TryGetLatest(8, out var latest));
        Assert.Equal("other", latest);
    }

    [Fact]
    public async Task Default_capacity_blocks_the_sixty_fifth_publish_and_releases_blocked_writers_on_dispose()
    {
        using var provider = Build(o => o.AddTopic<int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISubscriber<int>>();
        var publisher = provider.GetRequiredService<IPublisher<int>>();
        Assert.Throws<ArgumentOutOfRangeException>(() => subscriber.StreamAsync(new(-1), cancellationToken: Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => subscriber.StreamAsync(new(1, (PubSubOverflowPolicy)4), cancellationToken: Token));
        await using var reader = subscriber.StreamAsync(cancellationToken: Token).GetAsyncEnumerator(Token);
        for (var i = 0; i < 64; i++)
            await publisher.PublishAsync(i, Token);
        var blocked = publisher.PublishAsync(64, Token);
        Assert.False(blocked.IsCompleted);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(0, reader.Current);
        await blocked;
        var next = publisher.PublishAsync(65, Token);
        Assert.False(next.IsCompleted);
        await reader.DisposeAsync();
        await next;
        Assert.Equal(0, subscriber.SubscriberCount);
    }

    [Theory]
    [InlineData(PubSubOverflowPolicy.DropOldest, 2)]
    [InlineData(PubSubOverflowPolicy.DropWrite, 1)]
    [InlineData(PubSubOverflowPolicy.FailSubscriber, 1)]
    public async Task Overflow_is_local_to_the_full_reader(PubSubOverflowPolicy policy, int retained)
    {
        using var provider = Build(o => o.AddTopic<int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISubscriber<int>>();
        var publisher = provider.GetRequiredService<IPublisher<int>>();
        await using var reader = subscriber.StreamAsync(new(1, policy), cancellationToken: Token).GetAsyncEnumerator(Token);
        var sent = new List<int>();
        using var other = subscriber.Subscribe(sent.Add);
        await publisher.PublishAsync(1, Token);
        await publisher.PublishAsync(2, Token);
        Assert.Equal([1, 2], sent);
        Assert.Equal(policy == PubSubOverflowPolicy.FailSubscriber ? 1 : 2, subscriber.SubscriberCount);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(retained, reader.Current);
        if (policy == PubSubOverflowPolicy.FailSubscriber)
            await Assert.ThrowsAsync<PubSubOverflowException>(async () => await reader.MoveNextAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Either_cancellation_source_detaches_a_pending_reader(bool cancelStream)
    {
        using var provider = Build(o => o.AddTopic<int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISubscriber<int>>();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var enumeration = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await using var reader = subscriber.StreamAsync(cancellationToken: source.Token).GetAsyncEnumerator(enumeration.Token);
        var pending = reader.MoveNextAsync();
        Assert.False(pending.IsCompleted);
        await (cancelStream ? source : enumeration).CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(0, subscriber.SubscriberCount);
    }

    [Theory]
    [InlineData(ServiceLifetime.Scoped)]
    [InlineData(ServiceLifetime.Singleton)]
    public async Task Disposing_a_scope_closes_pending_streams(ServiceLifetime lifetime)
    {
        using var provider = Build(o => o.AddTopic<int>(lifetime));
        using var scope = provider.CreateScope();
        var subscriber = scope.ServiceProvider.GetRequiredService<ISubscriber<int>>();
        await using var reader = subscriber.StreamAsync(cancellationToken: Token).GetAsyncEnumerator(Token);
        var pending = reader.MoveNextAsync();
        Assert.False(pending.IsCompleted);
        scope.Dispose();
        Assert.False(await pending);
        Assert.Equal(0, subscriber.SubscriberCount);
    }
}
