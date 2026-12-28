using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Zendiator.PubSub;

namespace Zendiator;

public sealed class ZendiatorPubSubOptions
{
    internal sealed record Topic(ServiceLifetime? Lifetime, bool ReplayLatest, Action<IServiceCollection, ServiceLifetime, TopicOptions> Register);

    internal Dictionary<Type, Topic> Topics { get; } = [];

    public ServiceLifetime DefaultLifetime
    {
        get;
        set => field = Validate(value);
    } = ServiceLifetime.Scoped;

    public PublishStrategy PublishStrategy
    {
        get;
        set => field = (uint)value <= (uint)PublishStrategy.ParallelWhenAll ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public bool EnableTelemetry
    {
        get;
        set;
    }

    public ZendiatorPubSubOptions AddTopic<TMessage>(ServiceLifetime? lifetime = null, bool replayLatest = false) =>
        Add<IPublisher<TMessage>, ISubscriber<TMessage>, TopicLifetime<TMessage>>(lifetime, replayLatest,
            static options => new(options),
            static (topic, scope) => scope == ServiceLifetime.Transient ? new TransientPublisher<TMessage>(topic.Publisher) : topic.Publisher,
            static (topic, tracker) => new Subscriber<TMessage>(topic.Publisher, tracker));

    public ZendiatorPubSubOptions AddKeyedTopic<TKey, TMessage>(ServiceLifetime? lifetime = null, bool replayLatest = false) where TKey : notnull =>
        Add<IPublisher<TKey, TMessage>, ISubscriber<TKey, TMessage>, KeyedTopicCore<TKey, TMessage>>(lifetime, replayLatest,
            static options => new(options), static (core, _) => new Publisher<TKey, TMessage>(core),
            static (core, tracker) => new Subscriber<TKey, TMessage>(core, tracker));

    public ZendiatorPubSubOptions AddSyncTopic<TMessage>(ServiceLifetime? lifetime = null, bool replayLatest = false) =>
        Add<ISyncPublisher<TMessage>, ISyncSubscriber<TMessage>, SyncTopic<TMessage>>(lifetime, replayLatest,
            static options => new(options), static (core, _) => new SyncPublisher<TMessage>(core),
            static (core, tracker) => new SyncSubscriber<TMessage>(core, tracker));

    public ZendiatorPubSubOptions AddSyncKeyedTopic<TKey, TMessage>(ServiceLifetime? lifetime = null, bool replayLatest = false) where TKey : notnull =>
        Add<ISyncPublisher<TKey, TMessage>, ISyncSubscriber<TKey, TMessage>, KeyedTopicCore<TKey, TMessage>>(lifetime, replayLatest,
            static options => new(options), static (core, _) => new SyncPublisher<TKey, TMessage>(core),
            static (core, tracker) => new SyncSubscriber<TKey, TMessage>(core, tracker));

    private static ServiceLifetime Validate(ServiceLifetime value) =>
        (uint)value <= (uint)ServiceLifetime.Transient ? value : throw new ArgumentOutOfRangeException(nameof(value));

    private ZendiatorPubSubOptions Add<TPublisher, TSubscriber, TCore>(ServiceLifetime? lifetime, bool replayLatest,
        Func<TopicOptions, TCore> create, Func<TCore, ServiceLifetime, TPublisher> publisher, Func<TCore, PubSubScopeTracker?, TSubscriber> subscriber)
        where TCore : class where TSubscriber : class where TPublisher : class
    {
        if (lifetime.HasValue)
            Validate(lifetime.Value);
        var key = typeof(TPublisher);
        Topics[key] = new(lifetime, replayLatest, (services, scope, options) =>
        {
            var shared = scope == ServiceLifetime.Singleton;
            services.Add(new ServiceDescriptor(typeof(TCore), key, (_, _) => create(options), shared ? scope : ServiceLifetime.Scoped));
            services.Add(new ServiceDescriptor(key, sp => publisher(sp.GetRequiredKeyedService<TCore>(key), scope), scope));
            services.Add(new ServiceDescriptor(typeof(TSubscriber), sp => subscriber(sp.GetRequiredKeyedService<TCore>(key),
                shared && sp != sp.GetRequiredService<PubSubRoot>().Provider ? sp.GetRequiredService<PubSubScopeTracker>() : null),
                shared ? ServiceLifetime.Transient : scope));
        });
        return this;
    }
}

internal sealed record PubSubRoot(IServiceProvider Provider);

public static class ZendiatorPubSubServiceCollectionExtensions
{
    private sealed class Registration
    {
        private readonly ZendiatorPubSubOptions _explicit = new();
        private readonly ZendiatorPubSubOptions _discovered = new();
        private readonly List<ServiceDescriptor> _descriptors = [];

        internal void Apply(IServiceCollection services, Action<ZendiatorPubSubOptions>? configure, Action<ZendiatorPubSubOptions>? discovered)
        {
            configure?.Invoke(_explicit);
            discovered?.Invoke(_discovered);
            foreach (var descriptor in _descriptors)
                services.Remove(descriptor);
            _descriptors.Clear();
            var start = services.Count;
            foreach (var entry in _discovered.Topics)
                if (!_explicit.Topics.ContainsKey(entry.Key))
                    Register(entry.Value);
            foreach (var topic in _explicit.Topics.Values)
                Register(topic);
            for (var i = start; i < services.Count; i++)
                _descriptors.Add(services[i]);

            void Register(ZendiatorPubSubOptions.Topic topic) =>
                topic.Register(services, topic.Lifetime ?? _explicit.DefaultLifetime,
                    new TopicOptions(_explicit.PublishStrategy, topic.ReplayLatest, _explicit.EnableTelemetry || _discovered.EnableTelemetry));
        }
    }

    public static IServiceCollection AddZendiatorPubSub(this IServiceCollection services, Action<ZendiatorPubSubOptions>? configure = null) =>
        AddZendiatorPubSub(services, configure, static _ => { });

    public static IServiceCollection AddZendiatorPubSub(this IServiceCollection services, Action<ZendiatorPubSubOptions>? configure,
        Action<ZendiatorPubSubOptions> discovered)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(discovered);
        var registration = services.FirstOrDefault(d => d.ServiceType == typeof(Registration))?.ImplementationInstance as Registration;
        if (registration == null)
        {
            services.AddSingleton(registration = new Registration());
            services.TryAddSingleton(static sp => new PubSubRoot(sp));
            services.TryAddScoped(static _ => new PubSubScopeTracker());
        }
        registration.Apply(services, configure, discovered);
        return services;
    }
}
