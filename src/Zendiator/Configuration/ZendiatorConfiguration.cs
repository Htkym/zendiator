using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

public readonly struct Route
{
    /// <summary>Matches concrete messages assignable to T. Use this expression only in a registration predicate.</summary>
    public bool IsAssignableTo<T>() => throw new InvalidOperationException("Route predicates run at compile time.");

    /// <summary>Matches messages annotated with TAttribute.</summary>
    public bool HasAttribute<TAttribute>() where TAttribute : Attribute => throw new InvalidOperationException("Route predicates run at compile time.");
}

/// <summary>Declares routes at a direct AddZendiator call. The generator reads unconditional statements in the configuration lambda.</summary>
public sealed class ZendiatorConfiguration
{
    /// <summary>Overrides the inferred mediator lifetime and supplies the default for unshared receivers.</summary>
    public ServiceLifetime? Lifetime
    {
        get;
        set => field = value is { } lifetime && (uint)lifetime > 2 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
    }

    /// <summary>Sets the default for events without an attribute or call-specific strategy.</summary>
    public PublishStrategy PublishStrategy
    {
        get;
        set => field = (uint)value > 2 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
    }

    /// <summary>Imports unconditional registrations from TModule.Configure(ZendiatorConfiguration).</summary>
    public void AddModule<TModule>()
    {
    }
    /// <summary>Selects accessible handlers marked with HandlerAttribute in the assembly containing T.</summary>
    public void ScanHandlers<T>()
    {
    }
    /// <summary>Selects an attributed handler type, including a closed generic type.</summary>
    public void AddHandler<T>()
    {
    }
    /// <summary>Adds a concrete event route even when only base or interface subscribers exist.</summary>
    public void AddNotification<T>() where T : INotification
    {
    }
    /// <summary>Applies a stage in registration order. Filter messages with a predicate such as static r =&gt; r.IsAssignableTo&lt;ICommand&gt;().</summary>
    public void UseMiddleware<T>(Func<Route, bool>? when = null)
    {
    }
    /// <summary>Closes generic middleware over the request and optional result type for each matching route at compile time.</summary>
    public void AddOpenMiddleware(Type middleware, Func<Route, bool>? when = null) => ArgumentNullException.ThrowIfNull(middleware);
    /// <summary>Generates typed overloads for a union whose cases share a dispatch family and compatible results.</summary>
    public void RequestUnion<T>()
    {
    }
    /// <summary>Generates an inline union and dispatch overload for the selected request routes.</summary>
    public void GenerateRequestUnion(string name, Func<Route, bool>? when = null)
    {
    }
    /// <summary>Generates publication overloads for a union of notification types.</summary>
    public void NotificationUnion<T>()
    {
    }
    /// <summary>Forwards notifications to in-process subscribers after static handlers finish.</summary>
    public void UsePubSub()
    {
    }
    /// <summary>Enables dispatch instrumentation when a listener subscribes to the Zendiator activity source.</summary>
    public void UseOpenTelemetry()
    {
    }
}
