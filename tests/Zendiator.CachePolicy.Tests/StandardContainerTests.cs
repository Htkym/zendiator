using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Zendiator.CachePolicy.Tests;

public sealed class StandardContainerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Custom_mediator_factory_keeps_di_ownership_and_handler_lifetime(bool registerAfter)
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        var calls = 0;
        services.AddTransient<Guid0Handler>(_ =>
        {
            calls++;
            return new();
        });
        services.AddZendiator();
        var create = services.Single(d => d.ServiceType == typeof(IZendiator)).ImplementationFactory!;
        services.RemoveAll<IZendiator>();

        var factoryCalls = 0;
        IZendiator Factory(IServiceProvider provider)
        {
            factoryCalls++;
            return (IZendiator)create(provider);
        }

        if (!registerAfter)
            services.AddScoped<IZendiator>(Factory);
        services.AddZendiator();
        if (registerAfter)
            services.AddScoped<IZendiator>(Factory);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<IZendiator>());
        Assert.Equal(1, factoryCalls);
        Assert.Equal(0, calls);
        Assert.NotEqual(await mediator.SendAsync(new Guid0(), token), await mediator.SendAsync(new Guid0(), token));
        Assert.Equal(2, calls);
    }
}
