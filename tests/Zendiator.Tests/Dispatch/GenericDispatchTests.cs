using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.Tests;

public sealed class GenericDispatchTests
{
    [Fact]
    public async Task Closed_generic_route_checks_arguments_before_resolving_the_pipeline()
    {
        await using var provider = Services().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<ArgumentNullException>(() => { _ = mediator.SendAsync((GetById<User>)null!, cancellation.Token); });
        var error = Assert.Throws<OperationCanceledException>(() => { _ = mediator.SendAsync(new GetById<User>(1), cancellation.Token); });
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(scope.ServiceProvider.GetRequiredService<Trace>().Events);
    }

    private static async ValueTask<T> Load<T>(IZendiator sender, int id, CancellationToken cancellationToken)
        where T : class =>
        (T)(await sender.SendObjectAsync(new GetById<T>(id), cancellationToken))!;

    [Fact]
    public void Generated_registration_can_restore_scoped_dependencies()
    {
        var services = new ServiceCollection();
        services.AddTestRoutes();
        Assert.Equal(ServiceLifetime.Scoped,
            Assert.Single(services, d => d.ServiceType == typeof(BoomHandler)).Lifetime);
    }

    [Fact]
    public async Task Closed_constructions_resolve_their_own_dependencies()
    {
        UserRepository.Calls = 0;
        ProductRepository.Calls = 0;
        await using var provider = Services().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var user = await mediator.SendAsync(new GetById<User>(1), TestToken);
        var product = await mediator.SendAsync(new GetById<Product>(2), TestToken);
        Assert.Equal(new User(1, "user-1"), user);
        Assert.Equal(new Product(2, "code-2"), product);
        Assert.Equal(1, UserRepository.Calls);
        Assert.Equal(1, ProductRepository.Calls);
        Assert.Equal(
            ["outer", "middle", "inner", "/inner", "/middle", "/outer", "outer", "middle", "inner", "/inner", "/middle", "/outer"],
            scope.ServiceProvider.GetRequiredService<Trace>().Events);
    }

    [Fact]
    public async Task Generic_callers_use_registered_closed_routes()
    {
        await using var provider = Services().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(new User(3, "user-3"), await Load<User>(mediator, 3, CancellationToken.None));
        Assert.Equal(new Product(4, "code-4"), await Load<Product>(mediator, 4, CancellationToken.None));
    }

    [Fact]
    public async Task Closed_factory_overrides_win_for_their_construction()
    {
        var fixedUser = new User(9, "fixed");
        var services = Services(s => s.AddScoped<GetByIdHandler<User>>(_ => new GetByIdHandler<User>(new FixedUserRepository(fixedUser))));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(fixedUser, await mediator.SendAsync(new GetById<User>(9), TestToken));
        Assert.Equal(new Product(9, "code-9"), await mediator.SendAsync(new GetById<Product>(9), TestToken));
    }

    [Fact]
    public async Task Generic_void_commands_run_without_unit()
    {
        DeleteEntitiesHandler<User>.Deleted.Clear();
        await using var provider = Services().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        await mediator.SendAsync(new DeleteEntities<User>([1, 2]), TestToken);
        Assert.Equal(["User:1", "User:2"], DeleteEntitiesHandler<User>.Deleted);
        Assert.Equal(["cmd", "/cmd"], scope.ServiceProvider.GetRequiredService<Trace>().Events);
    }

    private sealed class FixedUserRepository(User user) : IRepository<User>
    {
        public ValueTask<User> GetAsync(int id, CancellationToken cancellationToken) => new(user);
    }
}
