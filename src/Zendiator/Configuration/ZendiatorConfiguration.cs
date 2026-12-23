using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

public readonly struct Route
{
    public bool IsAssignableTo<T>() => throw new InvalidOperationException("Route predicates run at compile time.");
}

public sealed class ZendiatorConfiguration
{
    public ServiceLifetime? Lifetime { get; set; }
    public PublishStrategy PublishStrategy { get; set; }

    public void ScanHandlers<T>() { }
    public void AddHandler<T>() { }
    public void AddNotification<T>() where T : INotification { }
    public void UseMiddleware<T>(Func<Route, bool>? when = null) { }
    public void AddOpenMiddleware(Type middleware, Func<Route, bool>? when = null) { }
    public void RequestUnion<T>() { }
    public void NotificationUnion<T>() { }
    public void UseOpenTelemetry() { }
}
