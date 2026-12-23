using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

public static class ZendiatorServiceCollectionExtensions
{
    public static IServiceCollection AddZendiator<TComposition>(this IServiceCollection services, Action<ZendiatorConfiguration>? configure = null) =>
        throw MissingGenerator();

    public static IServiceCollection AddZendiator(this IServiceCollection services, Action<ZendiatorConfiguration>? configure = null) =>
        throw MissingGenerator();

    private static InvalidOperationException MissingGenerator() =>
        new("Call AddZendiator directly with the Zendiator generator enabled.");
}
