using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;
using Zendiator.PubSub;
using Zendiator.Testing;

namespace Bridge;

public sealed class PubSubBridgeTests
{
    public readonly record struct Changed(List<int> Calls) : INotification;

    [Handler]
    public sealed class Observer : ISyncNotificationHandler<Changed>
    {
        public void Handle(in Changed notification, CancellationToken cancellationToken) => notification.Calls.Add(1);
    }

    public sealed record Notify : IRequest<int>;

    [Handler]
    public sealed class Relay<T>(Generated.Observer.IZendiator sender, ISubscriber<Changed> subscriber) : IRequestHandler<Notify, int>
    {
        public async ValueTask<int> HandleAsync(Notify request, CancellationToken token)
        {
            using var subscription = subscriber.Subscribe(message => message.Calls.Add(2));
            var note = new Changed([]);
            await sender.PublishAsync(note, token);
            return note.Calls.Sum();
        }
    }

    [Fact]
    public async Task Test_proxy_shares_the_generated_topic_with_the_production_subscriber()
    {
        var spy = new ZendiatorSpy();
        var mediator = ZendiatorTest.Create<Relay<int>>(spy: spy);
        Assert.Equal(3, await mediator.SendAsync(new Notify(), TestContext.Current.CancellationToken));
        Assert.Equal([1, 2], Assert.IsType<Changed>(spy.Calls[1]).Calls);
    }

    [Handler]
    public sealed class PairRelay<T>(IPublisher<KeyValuePair<int, int>> publisher) : IRequestHandler<Notify, int>
    {
        public async ValueTask<int> HandleAsync(Notify request, CancellationToken token)
        {
            await publisher.PublishAsync(new(6, 7), token);
            return 42;
        }
    }

    [Fact]
    public async Task Test_proxy_recognizes_a_single_generic_message_with_two_type_arguments()
    {
        var spy = new ZendiatorSpy();
        var mediator = ZendiatorTest.Create<PairRelay<int>>(spy: spy);
        await mediator.SendAsync(new Notify(), TestContext.Current.CancellationToken);
        Assert.Equal(KeyValuePair.Create(6, 7), Assert.IsType<KeyValuePair<int, int>>(spy.Calls[1]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Static_handlers_precede_dynamic_subscribers_and_explicit_lifetimes_win(bool explicitFirst)
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        void Configure() => services.AddZendiatorPubSub(o => o.AddTopic<Changed>(ServiceLifetime.Singleton, replayLatest: true));
        if (explicitFirst)
            Configure();
        services.AddZendiator<Observer>(c =>
        {
            c.AddHandler<Observer>();
            c.UsePubSub();
        });
        if (!explicitFirst)
            Configure();
        await using var provider = services.BuildServiceProvider(true);
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var mediator = sp.GetRequiredService<Generated.Observer.IZendiator>();
        var note = new Changed([]);
        await mediator.PublishAsync(note, token);
        var subscriber = provider.GetRequiredService<ISubscriber<Changed>>();
        using var dynamicHandler = subscriber.Subscribe(c => c.Calls.Add(2), replayLatest: true);
        using var sync = sp.GetRequiredService<ISyncSubscriber<Changed>>().Subscribe((Changed c) => c.Calls.Add(3));
        await mediator.PublishAsync(note, token);
        mediator.Publish(in note, token);
        Assert.Equal([1, 2, 1, 2, 1, 3], note.Calls);
        using var failed = subscriber.Subscribe(_ => throw new InvalidOperationException());
        using var last = subscriber.Subscribe(c => c.Calls.Add(4));
        await Assert.ThrowsAsync<AggregateException>(async () =>
            await mediator.PublishAsync(note, token, PublishStrategy.SequentialContinueAndAggregate));
        Assert.Equal(4, note.Calls[^1]);
    }

    [Fact]
    public async Task Standalone_registration_closes_keyed_value_type_services_and_keeps_scopes_separate()
    {
        var services = new ServiceCollection();
        services.AddZendiatorPubSub();
        await using var provider = services.BuildServiceProvider(true);
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var value = 0;
        using var sub = first.ServiceProvider.GetRequiredService<ISubscriber<int, long>>().Subscribe(9, n => value += (int)n);
        var token = TestContext.Current.CancellationToken;
        await first.ServiceProvider.GetRequiredService<IPublisher<int, long>>().PublishAsync(9, 4, token);
        await second.ServiceProvider.GetRequiredService<IPublisher<int, long>>().PublishAsync(9, 7, token);
        Assert.Equal(4, value);
    }
}
