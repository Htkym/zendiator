using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.Configuration.Tests;

public sealed class ConfigurationTests
{
    [Fact]
    public void Defaults_select_automatic_lifetime_and_sequential_fail_fast()
    {
        var options = new ZendiatorConfiguration();
        Assert.Null(options.Lifetime);
        Assert.Equal(PublishStrategy.SequentialStopOnFirstError, options.PublishStrategy);
        Assert.Equal(ClosedServiceCacheMode.Auto, new ZendiatorCompositionAttribute().ClosedServiceCache);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void Invalid_lifetime_and_publish_mode_fail_at_registration(int number)
    {
        var options = new ZendiatorConfiguration();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Lifetime = (ServiceLifetime)number);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.PublishStrategy = (PublishStrategy)number);
    }

    [Fact]
    public void Null_arguments_fail_fast()
    {
        var configuration = new ZendiatorConfiguration();
        Assert.Throws<ArgumentNullException>(() => configuration.AddOpenMiddleware(null!));
        Assert.Throws<ArgumentNullException>(() => ZendiatorServiceCollectionExtensions.AddZendiator(null!));
    }

    [Fact]
    public void Bootstrap_without_generation_fails_fast()
    {
        var services = new ServiceCollection();
        var error = Assert.Throws<InvalidOperationException>(() => services.AddZendiator());
        Assert.Contains("source generation", error.Message);
        Assert.Throws<InvalidOperationException>(() => services.AddZendiator(static _ => { }));
        Assert.Throws<InvalidOperationException>(() => services.AddZendiator<ConfigurationTests>());
        Assert.Empty(services);
    }
}
