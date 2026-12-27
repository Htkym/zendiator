global using static Zendiator.DiConfiguration.Tests.DiRuntimeTests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using NativeMediator = global::Zendiator.DiConfiguration.Tests.Generated.NativeDiStreams.IZendiator;

namespace Zendiator.DiConfiguration.Tests;

[Collection("DI runtime")]
public sealed class DiRuntimeTests
{
    internal static CancellationToken TestToken => TestContext.Current.CancellationToken;

    internal static ServiceCollection CreateServices(ServiceLifetime lifetime = ServiceLifetime.Scoped, bool staticForm = false,
        ServiceLifetime? dependencyLifetime = null, Action<IServiceCollection>? configureDependencies = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<StreamValidationTrace>();
        if (dependencyLifetime.HasValue || lifetime == ServiceLifetime.Singleton)
            ((IServiceCollection)services).Add(ServiceDescriptor.Describe(typeof(AddHandler), typeof(AddHandler), dependencyLifetime ?? lifetime));
        configureDependencies?.Invoke(services);
        if (staticForm)
        {
            ZendiatorServiceCollectionExtensions.AddZendiator(services, static c =>
            {
                c.ScanHandlers<DiMarker>();
                c.ScanHandlers<DiMarker>();
                c.AddHandler<GetByIdHandler<Item>>();
                c.AddHandler<ConstructHandler<ConstructedItem>>();
                c.AddHandler<GenericResetHandler<int>>();
                c.AddHandler<GenericResetAllHandler<int>>();
                c.AddHandler<ConstrainedBoxHandler<Span<byte>>>();
                c.AddOpenMiddleware(typeof(DiBehavior<,>));
                c.AddOpenMiddleware(typeof(DiVoidBehavior<>));
                c.AddOpenMiddleware(typeof(DiSyncBehavior<,>));
                c.AddOpenMiddleware(typeof(NewResponseBehavior<,>));
                c.UseMiddleware<ClosedBehavior<Add, int>>();
                c.AddNotification<Lonely>();
                c.AddNotification<ClosedNote<int>>();
            });
        }
        else
            RegisterDefault(services, lifetime);

        services.AddZendiator<NativeDiStreams>(c =>
        {
            c.AddHandler<DiNumbersHandler>();
            c.AddHandler<ValidatedStreamHandler>();
            c.AddHandler<OtherValidatedStreamHandler>();
            c.AddHandler<SharedStreamValidator>();
            c.AddHandler<MixedHandler>();
            c.UseMiddleware<DiStreamBehavior<DiNumbers, int>>();
            c.UseMiddleware<SharedStreamValidator>();
            c.UseMiddleware<EntryValidators<int>.Middle>();
            c.UseMiddleware<ValidatedStreamBehavior>();
        });
        return services;
    }

    private static void RegisterDefault(IServiceCollection services, ServiceLifetime lifetime) =>
        services.AddZendiator(c =>
        {
            c.ScanHandlers<DiMarker>();
            c.AddHandler<GetByIdHandler<Item>>();
            c.AddHandler<ConstructHandler<ConstructedItem>>();
            c.AddHandler<GenericResetHandler<int>>();
            c.AddHandler<GenericResetAllHandler<int>>();
            c.AddHandler<ConstrainedBoxHandler<Span<byte>>>();
            c.AddOpenMiddleware(typeof(DiBehavior<,>));
            c.AddOpenMiddleware(typeof(DiVoidBehavior<>));
            c.AddOpenMiddleware(typeof(DiSyncBehavior<,>));
            c.AddOpenMiddleware(typeof(NewResponseBehavior<,>));
            c.UseMiddleware<ClosedBehavior<Add, int>>();
            c.AddNotification<Lonely>();
            c.AddNotification<ClosedNote<int>>();
            c.Lifetime = lifetime;
        });

    [ZendiatorModule]
    public sealed class Routes
    {
        public static void Configure(ZendiatorConfiguration c)
        {
            c.AddHandler<AddHandler>();
            c.AddHandler<DiNumbersHandler>();
            c.AddModule<Filters>();
        }
    }

    [ZendiatorModule]
    public sealed class Filters
    {
        public static void Configure(ZendiatorConfiguration c)
        {
            c.UseMiddleware<Adjust>(when: static r => (r.IsAssignableTo<Add>() || r.IsAssignableTo<IStreamRequest<int>>()) && !r.HasAttribute<ObsoleteAttribute>());
            c.UseMiddleware<Adjust>(when: static r => r.HasAttribute<ObsoleteAttribute>());
        }
    }

    public sealed class Adjustment
    {
        public int Value
        {
            get; set;
        }
    }

    public sealed class Adjust
    {
        public static int After(Add request, int result, Adjustment adjustment, IDisposable? optional) =>
            result + adjustment.Value + (optional == null ? 0 : 1);

        public static int Map(DiNumbers request, int item, Adjustment adjustment) => item + adjustment.Value;
    }

    [Fact]
    public async Task Nested_modules_filter_callbacks_and_resolve_arguments_in_the_current_scope()
    {
        var services = new ServiceCollection().AddScoped<Adjustment>();
        services.AddZendiator<Routes>(static c => c.AddModule<Routes>());
        await using var provider = services.BuildServiceProvider(true);
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Adjustment>().Value = 6;
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Routes.IZendiator>();
        Assert.Equal(9, await mediator.SendAsync(new Add(1, 2), TestToken));
        var items = new List<int>();
        await foreach (var item in mediator.StreamAsync(new DiNumbers(2), TestToken))
            items.Add(item);
        Assert.Equal([6, 7], items);
    }

    [Fact]
    public async Task Di_scans_marked_handlers_and_dispatches_through_the_generated_interface()
    {
        DiBehavior<Add, int>.Calls = 0;
        var services = CreateServices();
        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IZendiator));
        Assert.NotNull(descriptor.ImplementationFactory);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        Assert.Equal(ServiceLifetime.Transient, Assert.Single(services, d => d.ServiceType == typeof(AddHandler)).Lifetime);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(Mediator));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<IZendiator>());
        Assert.Null(scope.ServiceProvider.GetService<Mediator>());
        Assert.Equal(7, await mediator.SendAsync(new Add(3, 4), TestToken));
        Assert.Equal(1, DiBehavior<Add, int>.Calls);
    }

    [Fact]
    public void Dependency_lifetime_can_restore_scope_sharing()
    {
        var services = CreateServices(dependencyLifetime: ServiceLifetime.Scoped);
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(services, d => d.ServiceType == typeof(AddHandler)).Lifetime);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Same(scope.ServiceProvider.GetRequiredService<AddHandler>(), scope.ServiceProvider.GetRequiredService<AddHandler>());
    }

    [Fact]
    public async Task Static_form_registers_through_the_same_registrar()
    {
        await using var provider = CreateServices(staticForm: true).BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        Assert.Equal(7, await scope.ServiceProvider.GetRequiredService<IZendiator>().SendAsync(new Add(3, 4), TestToken));
    }

    [Fact]
    public async Task Providers_stay_independent_with_shared_structure()
    {
        await using var first = CreateServices().BuildServiceProvider();
        await using var second = CreateServices().BuildServiceProvider();
        await using var scopeA = first.CreateAsyncScope();
        await using var scopeB = second.CreateAsyncScope();
        Assert.Equal(3, await scopeA.ServiceProvider.GetRequiredService<IZendiator>().SendAsync(new Add(1, 2), TestToken));
        Assert.Equal(3, await scopeB.ServiceProvider.GetRequiredService<IZendiator>().SendAsync(new Add(1, 2), TestToken));
        Assert.NotSame(
            scopeA.ServiceProvider.GetRequiredService<AddHandler>(),
            scopeB.ServiceProvider.GetRequiredService<AddHandler>());
    }

    [Fact]
    public async Task Reregistration_keeps_single_execution()
    {
        ClearHandler.Cleared.Clear();
        var services = CreateServices();
        RegisterDefault(services, ServiceLifetime.Scoped);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IZendiator>().SendAsync(new Clear(9), TestToken);
        Assert.Equal([9], ClearHandler.Cleared);
    }

    [Fact]
    public async Task Void_generic_notifications_multi_and_sync_match()
    {
        ClearHandler.Cleared.Clear();
        ChangedFirst.Seen.Clear();
        ChangedSecond.Seen.Clear();
        ChangedThird.Seen.Clear();
        ChangedOrder.Events.Clear();
        PingAllHandlerA.Got.Clear();
        PingAllHandlerB.Got.Clear();
        WipeHandler.Got.Clear();
        await using var provider = CreateServices().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

        await mediator.SendAsync(new Clear(1), TestToken);
        Assert.Equal([1], ClearHandler.Cleared);

        var item = await mediator.SendAsync(new GetById<Item>(2), TestToken);
        Assert.Equal(new Item(2), item);

        await mediator.PublishAsync(new Changed(3), TestToken);
        Assert.Equal([3], ChangedFirst.Seen);
        Assert.Equal([30], ChangedSecond.Seen);
        Assert.Equal([300], ChangedThird.Seen);
        Assert.Equal(["second:3", "first:3", "third:3"], ChangedOrder.Events);

        await mediator.PublishAsync(new Lonely(), TestToken);
        await mediator.PublishAsync(new Changed(4), TestToken);
        Assert.Equal([3, 4], ChangedFirst.Seen);

        var pair = await mediator.SendAllAsync(new Pair(5), TestToken);
        Assert.Equal([6, 50], pair);
        await mediator.SendAllAsync(new PingAll("hi"), TestToken);
        Assert.Equal(["a:hi"], PingAllHandlerA.Got);
        Assert.Equal(["b:hi"], PingAllHandlerB.Got);

        Span<byte> bytes = stackalloc byte[6];
        Assert.Equal(6, mediator.Send(new Parse(bytes), TestToken));
        mediator.Send(new Wipe(7), TestToken);
        Assert.Equal([7], WipeHandler.Got);
        Assert.Equal([4, 5], mediator.SendAll(new AddSync(3), TestToken));

        Assert.Equal(global::Zendiator.Unit.Value, await mediator.SendAsync(new LegacyWork(), TestToken));
    }

    [Fact]
    public async Task Singleton_lifetime_flows_per_call()
    {
        await using var provider = CreateServices(ServiceLifetime.Singleton).BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        AddHandler first;
        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.Equal(5, await scope.ServiceProvider.GetRequiredService<IZendiator>().SendAsync(new Add(2, 3), TestToken));
            first = scope.ServiceProvider.GetRequiredService<AddHandler>();
        }
        await using (var scope = provider.CreateAsyncScope())
            Assert.Same(first, scope.ServiceProvider.GetRequiredService<AddHandler>());
    }

    [Fact]
    public async Task Di_stream_is_lazy_scope_safe_and_pipelined()
    {
        DiNumbersHandler.Calls = 0;
        DiStreamBehavior<DiNumbers, int>.Calls = 0;
        await using var provider = CreateServices().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<NativeMediator>();
        var stream = mediator.StreamAsync(new DiNumbers(4), TestToken);
        Assert.Equal(0, DiNumbersHandler.Calls);
        var items = new List<int>();
        await foreach (var i in stream)
            items.Add(i);
        Assert.Equal([0, 1, 2, 3], items);
        Assert.Equal(1, DiNumbersHandler.Calls);
        Assert.Equal(1, DiStreamBehavior<DiNumbers, int>.Calls);
        await foreach (var _ in mediator.StreamAsync(new DiNumbers(1), TestToken))
        {
        }
        Assert.Equal(2, DiNumbersHandler.Calls);
    }
}

[ZendiatorComposition("NativeDiStreams")]
public sealed class NativeDiStreams;
