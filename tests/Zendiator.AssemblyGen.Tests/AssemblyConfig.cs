using Microsoft.Extensions.DependencyInjection;

namespace Zendiator.AssemblyGen.Tests;

internal static class AssemblyConfig
{
    public static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddScoped<Trace>();
        services.AddZendiator(c =>
        {
            c.ScanHandlers<AssemblyMarker>();
            c.AddOpenMiddleware(typeof(TracingBehavior<,>));
        });
        return services;
    }
}
