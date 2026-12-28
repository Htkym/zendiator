namespace Zendiator;

/// <summary>Generates a two-case union with typed storage for a public readonly partial struct.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<TFirst, TSecond> : Attribute;
