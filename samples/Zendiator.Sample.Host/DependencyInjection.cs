using Microsoft.Extensions.DependencyInjection;
using Zendiator.Sample.Application;

namespace Zendiator.Sample.Host;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services) =>
        services.AddZendiator(static configuration =>
        {
            configuration.ScanHandlers<ApplicationAssemblyMarker>();
            configuration.AddHandler<GetHouseholdCountHandler<HostMarker>>();
            configuration.AddOpenMiddleware(typeof(LoggingBehavior<,>));
            configuration.AddOpenMiddleware(typeof(StreamLoggingBehavior<,>));
        });
}
