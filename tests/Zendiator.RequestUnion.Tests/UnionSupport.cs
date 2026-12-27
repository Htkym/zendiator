using System;

namespace System.Runtime.CompilerServices;

[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class)]
public sealed class UnionAttribute : Attribute;

public interface IUnion
{
    object? Value
    {
        get;
    }
}
