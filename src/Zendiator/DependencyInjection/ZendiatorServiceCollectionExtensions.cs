using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

public static class ZendiatorServiceCollectionExtensions
{
    /// <summary>Registers a generated mediator for the marker type. Supply selections directly in the configuration lambda.</summary>
    public static IServiceCollection AddZendiator<TComposition>(this IServiceCollection services, Action<ZendiatorConfiguration>? configure = null) =>
        throw MissingGenerator(services);

    /// <summary>Registers Zendiator.IZendiator. Without an explicit handler selection, the generator scans the calling assembly.</summary>
    public static IServiceCollection AddZendiator(this IServiceCollection services, Action<ZendiatorConfiguration>? configure = null) =>
        throw MissingGenerator(services);

    private static InvalidOperationException MissingGenerator(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new("Call AddZendiator directly with Zendiator source generation enabled.");
    }
}
