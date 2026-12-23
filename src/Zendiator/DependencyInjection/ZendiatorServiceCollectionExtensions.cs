using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

public static class ZendiatorServiceCollectionExtensions
{
    public static IServiceCollection AddZendiator<TComposition>(this IServiceCollection services, Action<ZendiatorConfiguration>? configure = null) =>
        throw MissingGenerator(services);

    public static IServiceCollection AddZendiator(this IServiceCollection services, Action<ZendiatorConfiguration>? configure = null) =>
        throw MissingGenerator(services);

    private static InvalidOperationException MissingGenerator(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new("Call AddZendiator directly with Zendiator source generation enabled.");
    }
}
