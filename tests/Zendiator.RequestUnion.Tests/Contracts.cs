extern alias fake;

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Zendiator;

[assembly: InternalsVisibleTo("App")]

namespace UnionProbe.Contracts
{
    public union MetadataRequest(ReferenceRequest, StructRequest)
    {
        [CompilerGenerated] public MetadataRequest(string name, int number) : this(new StructRequest($"{name}{number}")) { }
        [CompilerGenerated] public MetadataRequest() : this(new StructRequest(" metadata ")) { }
        public MetadataRequest(string name, bool reference) : this(new ReferenceRequest(reference ? name : "")) { }
        internal MetadataRequest(string name) : this(new ReferenceRequest(name)) { }
        private MetadataRequest(int number) : this(new ReferenceRequest($"Metadata {number}")) { }

        public static MetadataRequest FromNumber(int number) => new(number);
    }

    public union ObliviousChoice<T>(ReferenceRequest, StructRequest);
    public union Outcome(Success, Failure);

    public sealed record ReferenceRequest(string Name) : IRequest<Outcome>;
    public readonly record struct StructRequest(string Name) : IRequest<Outcome>;
    public sealed record Success(string Name);
    public readonly record struct Failure(string Field);

    public union EquivalentCases(Box<dynamic>, Box<(int Number, string Text)>, ObliviousRequest);
    public sealed record Box<T>(T Value) : IRequest<string>;
    public union DynamicResultRequest(DynamicRequest<dynamic>, ObjectRequest);
    public union AllDynamicResultRequest(DynamicRequest<dynamic>, SecondDynamicRequest<dynamic>);
    public sealed record DynamicRequest<T>(T Value) : IRequest<T> where T : class;
    public sealed record SecondDynamicRequest<T>(T Value) : IRequest<T> where T : class;
    public readonly struct ObjectRequest : IRequest<object>;

    public static class DynamicRequests
    {
        public static DynamicRequest<dynamic> First(string value) => new(value);
        public static SecondDynamicRequest<dynamic> Second(string value) => new(value);
        public static ValueTask<dynamic> Manual(AllDynamicResultRequest request) => request switch
        {
            DynamicRequest<dynamic> first => new((object)first.Value),
            SecondDynamicRequest<dynamic> second => new((object)second.Value),
            _ => throw new ArgumentException(nameof(request))
        };
    }

#nullable disable
    public sealed record ObliviousRequest(string Value) : IRequest<string>;
#nullable restore

    public record MetadataBase : IRequest<int>;
    public sealed record MetadataDerived : IRequest<int>;

    [Union]
    public readonly struct MalformedMetadata : IUnion
    {
        public object? Value { get; }

        [CompilerGenerated]
        public MalformedMetadata(MetadataBase value) => Value = value;
        public MalformedMetadata(MetadataDerived value) => Value = value;
    }

    [Union]
    public struct MutableValue : IUnion
    {
        private object? stored;
        public object? Value
        {
            [CompilerGenerated]
            get => stored ??= new StructRequest("spoofed");
        }

        [CompilerGenerated]
        public MutableValue(ReferenceRequest value) => stored = value;
        [CompilerGenerated]
        public MutableValue(StructRequest value) => stored = value;
    }

    [Union]
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    public readonly struct SpoofedValue : IUnion
    {
        private readonly object? stored;
        public static int ValueReads { get; private set; }
        public object? Value
        {
            [CompilerGenerated]
            get
            {
                ValueReads++;
                return stored ?? new StructRequest("spoofed");
            }
        }

        [CompilerGenerated]
        public SpoofedValue(ReferenceRequest value) => stored = value;
        [CompilerGenerated]
        public SpoofedValue(StructRequest value) => stored = value;
    }

    [Union]
    public readonly struct MissingUnionInterface
    {
        public object? Value { get; }

        [CompilerGenerated]
        public MissingUnionInterface(ReferenceRequest value) => Value = value;
        [CompilerGenerated]
        public MissingUnionInterface(StructRequest value) => Value = value;
    }

    [fake::System.Runtime.CompilerServices.UnionAttribute]
    public readonly struct ForeignUnionMarker : IUnion
    {
        public object? Value { get; }

        [CompilerGenerated]
        public ForeignUnionMarker(ReferenceRequest value) => Value = value;
        [CompilerGenerated]
        public ForeignUnionMarker(StructRequest value) => Value = value;
    }
}

namespace Shared
{
    public union Choice(A, B);
    public sealed class A : IRequest<int>;
    public readonly record struct B : IRequest<int>;
}
