using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityMediator = Zendiator.Tests.Generated.LifetimeRoutes.IZendiator;

namespace Zendiator.Tests;

[ZendiatorComposition]
public sealed class LifetimeRoutes;

public sealed class LifetimeTests
{
    private static void Register(IServiceCollection services, ServiceLifetime lifetime) =>
        services.AddZendiator<LifetimeRoutes>(c =>
        {
            c.AddHandler<IdentityHandler>();
            c.Lifetime = lifetime;
        });

    [Fact]
    public async Task Singleton_reuses_instances_across_scopes()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IdentityHandler>();
        Register(services, ServiceLifetime.Singleton);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Guid first;
        await using (var scope = provider.CreateAsyncScope())
            first = await scope.ServiceProvider.GetRequiredService<IdentityMediator>().SendAsync(new Identity(), TestToken);
        await using (var scope = provider.CreateAsyncScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IdentityMediator>();
            Assert.Equal(first, await mediator.SendAsync(new Identity(), TestToken));
            Assert.Same(provider.GetRequiredService<IdentityMediator>(), mediator);
        }
    }

    [Fact]
    public async Task Transient_handlers_are_not_captured_even_by_a_transient_mediator()
    {
        var services = new ServiceCollection();
        services.AddTransient<IdentityHandler>();
        Register(services, ServiceLifetime.Transient);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();

        var mediator = scope.ServiceProvider.GetRequiredService<IdentityMediator>();
        var identity = await mediator.SendAsync(new Identity(), TestToken);
        Assert.NotEqual(identity, await mediator.SendAsync(new Identity(), TestToken));
        var nextMediator = scope.ServiceProvider.GetRequiredService<IdentityMediator>();
        Assert.NotSame(mediator, nextMediator);
        Assert.NotEqual(identity, await nextMediator.SendAsync(new Identity(), TestToken));
    }

    [Fact]
    public void Invalid_lifetime_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Register(new ServiceCollection(), (ServiceLifetime)42));
    }

    [Fact]
    public async Task First_registration_wins_across_lifetimes()
    {
        var singletonFirst = new ServiceCollection();
        singletonFirst.AddSingleton<IdentityHandler>();
        Register(singletonFirst, ServiceLifetime.Singleton);
        Register(singletonFirst, ServiceLifetime.Transient);
        await using (var provider = singletonFirst.BuildServiceProvider())
        {
            var mediator = provider.GetRequiredService<IdentityMediator>();
            await using var scope = provider.CreateAsyncScope();
            Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<IdentityMediator>());
            Assert.Equal(await mediator.SendAsync(new Identity(), TestToken), await scope.ServiceProvider.GetRequiredService<IdentityMediator>().SendAsync(new Identity(), TestToken));
        }

        var scopedFirst = new ServiceCollection();
        Register(scopedFirst, ServiceLifetime.Scoped);
        Register(scopedFirst, ServiceLifetime.Singleton);
        await using (var provider = scopedFirst.BuildServiceProvider())
        {
            Guid first;
            await using (var scope = provider.CreateAsyncScope())
                first = await scope.ServiceProvider.GetRequiredService<IdentityMediator>().SendAsync(new Identity(), TestToken);
            await using (var scope = provider.CreateAsyncScope())
                Assert.NotEqual(first, await scope.ServiceProvider.GetRequiredService<IdentityMediator>().SendAsync(new Identity(), TestToken));
        }
    }
}
