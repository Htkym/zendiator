namespace Zendiator;

/// <summary>Generates a two-case union with typed storage for a public readonly partial struct.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<TFirst, TSecond> : Attribute;

[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<T1, T2, T3> : Attribute;

[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<T1, T2, T3, T4> : Attribute;

[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<T1, T2, T3, T4, T5> : Attribute;

[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<T1, T2, T3, T4, T5, T6> : Attribute;

[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<T1, T2, T3, T4, T5, T6, T7> : Attribute;

[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class InlineUnionAttribute<T1, T2, T3, T4, T5, T6, T7, T8> : Attribute;
