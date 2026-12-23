namespace Zendiator;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ZendiatorCompositionAttribute(string? key = null) : Attribute
{
    public string? Key { get; } = key;
    public ClosedServiceCacheMode ClosedServiceCache { get; set; } = ClosedServiceCacheMode.Auto;
    public bool EmitExecutionPlan
    {
        get; set;
    }
}

[AttributeUsage(AttributeTargets.Interface | AttributeTargets.Class, Inherited = false)]
public sealed class GenerateRequestJsonPolymorphismAttribute : Attribute;
