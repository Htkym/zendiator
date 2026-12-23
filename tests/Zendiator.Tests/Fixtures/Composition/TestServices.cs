global using static Zendiator.Tests.TestServices;
using Microsoft.Extensions.DependencyInjection;

namespace Zendiator.Tests;

public interface ITraced;

internal static class TestServices
{
    internal static CancellationToken TestToken => Xunit.TestContext.Current.CancellationToken;

    internal static ServiceCollection Services(Action<ServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddScoped<Trace>();
        services.AddScoped<AuditLog>();
        services.AddScoped<Gate>();
        services.AddScoped<IRepository<User>, UserRepository>();
        services.AddScoped<IRepository<Product>, ProductRepository>();
        services.AddScoped<NativeStreams.StreamProbe>();
        configure?.Invoke(services);
        services.AddTestRoutes();
        return services;
    }

    internal static void AddTestRoutes(this IServiceCollection services) => services.AddZendiator(c =>
    {
        c.ScanHandlers<Sum>();
        c.AddHandler<GetByIdHandler<User>>();
        c.AddHandler<GetByIdHandler<Product>>();
        c.AddHandler<DeleteEntitiesHandler<User>>();
        c.AddHandler<FanOutHandlerA<int>>();
        c.AddHandler<FanOutHandlerB<int>>();
        c.AddHandler<FanOutHandlerA<string>>();
        c.AddHandler<FanOutHandlerB<string>>();
        c.AddHandler<WipeHandlerA<int>>();
        c.AddHandler<WipeHandlerB<int>>();
        c.AddHandler<BoxHandler<int>>();
        c.AddHandler<BoxHandler<Span<byte>>>();
        c.AddHandler<MultiRowHandlerA<int>>();
        c.AddHandler<MultiRowHandlerB<int>>();
        c.AddHandler<MultiRowHandlerA<Span<int>>>();
        c.AddHandler<MultiRowHandlerB<Span<int>>>();
        c.AddHandler<ChangedHandler<int>>();
        c.AddHandler<ChangedHandler<string>>();
        c.AddOpenMiddleware(typeof(Outer<,>), when: static r => r.IsAssignableTo<ITraced>());
        c.AddOpenMiddleware(typeof(Middle<,>), when: static r => r.IsAssignableTo<ITraced>());
        c.AddOpenMiddleware(typeof(Inner<,>), when: static r => r.IsAssignableTo<ITraced>());
        c.UseMiddleware<Validation>();
        c.UseMiddleware<RetryBehavior>();
        c.UseMiddleware<TokenBehavior>();
        c.AddOpenMiddleware(typeof(CommandTracer<>), when: static r => r.IsAssignableTo<ICommand>());
        c.UseMiddleware<GuardBehavior>();
        c.UseMiddleware<FlakyRetryBehavior>();
        c.UseMiddleware<SwapTokenBehavior>();
        c.UseMiddleware<TopUpBehavior>();
        c.UseMiddleware<QuoteTaxBehavior>();
        c.UseMiddleware<VersionBumpBehavior>();
        c.UseMiddleware<MaybeGateBehavior>();
        c.UseMiddleware<BroadcastBehavior>();
        c.AddOpenMiddleware(typeof(SyncTrace<,>));
        c.AddOpenMiddleware(typeof(SyncTag<,>));
        c.UseMiddleware<ParseGateBehavior>();
        c.UseMiddleware<ParseBumpBehavior>();
        c.UseMiddleware<ParseFinalBehavior>();
        c.UseMiddleware<AddOneRetryBehavior>();
        c.UseMiddleware<AddTenSyncBehavior>();
        c.UseMiddleware<SyncSwapBehavior>();
        c.UseMiddleware<SumBumpBehavior>();
        c.AddOpenMiddleware(typeof(SyncVoidTrace<>));
    });
}
