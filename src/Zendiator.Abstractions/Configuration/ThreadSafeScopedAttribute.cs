namespace Zendiator;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface | AttributeTargets.Struct, Inherited = false)]
public sealed class ThreadSafeScopedAttribute : Attribute;
