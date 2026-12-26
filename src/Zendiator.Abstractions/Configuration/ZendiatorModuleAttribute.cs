namespace Zendiator;

/// <summary>Marks a class whose public static Configure(ZendiatorConfiguration) method supplies reusable registrations.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ZendiatorModuleAttribute : Attribute;
