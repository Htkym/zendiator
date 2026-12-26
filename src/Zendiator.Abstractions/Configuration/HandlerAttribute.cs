using Microsoft.Extensions.DependencyInjection;

namespace Zendiator;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method, Inherited = false)]
public sealed class HandlerAttribute : Attribute
{
    public ServiceLifetime Lifetime { get; set; } = ServiceLifetime.Scoped;
    public bool RequirePooledStream
    {
        get; set;
    }
}
