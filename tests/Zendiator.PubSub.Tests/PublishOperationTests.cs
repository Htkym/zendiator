using System.Threading.Tasks.Sources;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.PubSub.Tests;

public sealed partial class PubSubTests
{
    private sealed class Completion : IValueTaskSource
    {
        private ManualResetValueTaskSourceCore<bool> _source = new() { RunContinuationsAsynchronously = true };
        internal int Consumed;
        internal ValueTask Task => new(this, _source.Version);
        internal void Complete() => _source.SetResult(true);
        internal void Fail(Exception error) => _source.SetException(error);
        public ValueTaskSourceStatus GetStatus(short token) => _source.GetStatus(token);
        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
            _source.OnCompleted(continuation, state, token, flags);
        public void GetResult(short token)
        {
            Consumed++;
            _source.GetResult(token);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publication_consumes_completed_and_suspended_subscribers_once(bool multiple)
    {
        using var provider = Build(o => o.AddTopic<int>(ServiceLifetime.Singleton));
        var subscriber = provider.GetRequiredService<ISubscriber<int>>();
        var publisher = provider.GetRequiredService<IPublisher<int>>();
        var source = new Completion();
        using var active = subscriber.SubscribeAsync((_, _) => source.Task);
        var visits = 0;
        using var next = multiple ? subscriber.Subscribe(_ => visits++) : default;

        source.Complete();
        await publisher.PublishAsync(1);
        Assert.Equal(1, source.Consumed);
        Assert.Equal(multiple ? 1 : 0, visits);

        source = new Completion();
        var error = new FormatException();
        var pending = publisher.PublishAsync(2);
        Assert.False(pending.IsCompleted);
        var wait = Assert.ThrowsAsync<FormatException>(async () => await pending);
        source.Fail(error);
        Assert.Same(error, await wait);
        Assert.Equal(1, source.Consumed);
        Assert.Equal(multiple ? 1 : 0, visits);
    }

    private sealed class CustomPublisher : IPublisher<int>
    {
        public ValueTask PublishAsync(int message, CancellationToken cancellationToken, PublishStrategy? strategy) =>
            message == 42 && cancellationToken == default && strategy == null
                ? ValueTask.FromException(new InvalidOperationException())
                : throw new ArgumentException();
    }

    [Fact]
    public async Task Message_only_dispatch_forwards_to_custom_publishers_and_converts_to_a_value_task()
    {
        IPublisher<int> publisher = new CustomPublisher();
        ValueTask pending = publisher.PublishAsync(42);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await pending);
    }
}
