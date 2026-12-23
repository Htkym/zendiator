using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

public readonly struct Route
{
    public bool IsAssignableTo<T>() => throw new InvalidOperationException("Route predicates run at compile time.");
}

public sealed class ZendiatorConfiguration
{
    public ServiceLifetime? Lifetime
    {
        get;
        set => field = value is { } lifetime && (uint)lifetime > 2 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
    }

    public PublishStrategy PublishStrategy
    {
        get;
        set => field = (uint)value > 2 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
    }

    public void ScanHandlers<T>()
    {
    }
    public void AddHandler<T>()
    {
    }
    public void AddNotification<T>() where T : INotification
    {
    }
    public void UseMiddleware<T>(Func<Route, bool>? when = null)
    {
    }
    public void AddOpenMiddleware(Type middleware, Func<Route, bool>? when = null) => ArgumentNullException.ThrowIfNull(middleware);
    public void RequestUnion<T>()
    {
    }
    public void NotificationUnion<T>()
    {
    }
    public void UseOpenTelemetry()
    {
    }
}
