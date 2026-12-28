using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

internal static class InlineUnions
{
    private const string AttributeName = "Zendiator.InlineUnionAttribute`2";
    private const string Contracts = "System.Runtime.CompilerServices.";

    internal static Declaration Read(GeneratorSyntaxContext context, CancellationToken token)
    {
        var model = context.SemanticModel;
        if (context.Node is InvocationExpressionSyntax call)
            return model.GetSymbolInfo(call, token).Symbol?.ContainingType?.ToDisplayString() == "Zendiator.ZendiatorConfiguration"
                ? new(null, Contracts: Support(model.Compilation)) : default;
        if (model.GetDeclaredSymbol(context.Node, token) is not INamedTypeSymbol union ||
            Marker(union, model.Compilation)?.ApplicationSyntaxReference is not { } reference ||
            reference.SyntaxTree != context.Node.SyntaxTree || !context.Node.Span.Contains(reference.Span))
            return default;
        var cases = Cases(union, model.Compilation);
        if (cases == null)
            return new(null, Issue.At("ZEN2000",
                $"Declare {union.Name} as a public readonly partial struct with two distinct, disjoint, non-nullable public class or struct cases and no storage or union members.",
                reference.GetSyntax(token).GetLocation()));
        var ns = union.ContainingNamespace;
        return new(Emit(ns.IsGlobalNamespace ? "" : ns.ToDisplayString(), union.Name,
            cases.Select(t => (Discovery.Name(t), t.IsReferenceType)).ToArray()), Contracts: Support(model.Compilation));
    }

    private static string? Support(Compilation compilation)
    {
        bool Has(string name) => compilation.GetTypeByMetadataName(Contracts + name) is { } type &&
            compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);
        var marker = Has("UnionAttribute") ? "" :
            "[global::System.AttributeUsage(global::System.AttributeTargets.Struct)] internal sealed class UnionAttribute : global::System.Attribute;";
        var contract = Has("IUnion") ? "" : "internal interface IUnion { object? Value { get; } }";
        return marker.Length == 0 && contract.Length == 0 ? null :
            $"#nullable enable\nnamespace System.Runtime.CompilerServices {{ {marker} {contract} }}";
    }

    private static AttributeData? Marker(INamedTypeSymbol type, Compilation compilation) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass is { Name: "InlineUnionAttribute", Arity: 2 } marker &&
            SymbolEqualityComparer.Default.Equals(marker.OriginalDefinition, compilation.GetTypeByMetadataName(AttributeName)));

    internal static bool Reserved(string name) =>
        name is "Value" or "HasValue" or "TryGetValue" or "_tag" ||
        name.StartsWith("_case", StringComparison.Ordinal) && int.TryParse(name.Substring(5), out _);

    internal static bool Available(Compilation compilation, string ns, string name)
    {
        if (!SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ||
            Reserved(name) || name is "Mediator" or "IZendiator" or "TestMediatorProxy" or "CancellationToken" or "ValueTask" or "CT" or
                "IServiceCollection" or "IServiceProvider" or "ServiceLifetime" or "Type" or "PublishStrategy" or
                "ZendiatorConfiguration" or "ZendiatorRuntime" or "Exception" or "ArgumentException" or "ArgumentNullException")
            return false;
        var scope = compilation.GlobalNamespace;
        foreach (var segment in ns.Split('.'))
        {
            scope = scope.GetMembers(segment.TrimStart('@')).OfType<INamespaceSymbol>().FirstOrDefault();
            if (scope == null)
                return true;
        }
        return !scope.GetMembers(name).Any(s => s is INamespaceSymbol or INamedTypeSymbol { Arity: 0 });
    }

    internal static bool ValidCase(ITypeSymbol type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsRefLikeType: false, IsStatic: false } &&
        type.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType) &&
        type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T && type.NullableAnnotation != NullableAnnotation.Annotated;

    internal static IReadOnlyList<ITypeSymbol>? Cases(INamedTypeSymbol union, Compilation compilation)
    {
        if (union is not
            {
                TypeKind: TypeKind.Struct, IsRecord: false, IsRefLikeType: false, IsReadOnly: true,
                IsGenericType: false, ContainingType: null, DeclaredAccessibility: Accessibility.Public
            } ||
            union.DeclaringSyntaxReferences.IsEmpty || compilation is not CSharpCompilation csharp)
            return null;
        var attribute = compilation.GetTypeByMetadataName(AttributeName);
        var markers = union.GetAttributes().Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass?.OriginalDefinition, attribute)).ToArray();
        if (attribute == null || Reserved(union.Name) || markers.Length != 1 || markers[0].AttributeClass is not { TypeArguments.Length: 2 } marker ||
            union.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is not StructDeclarationSyntax s ||
                !s.Modifiers.Any(SyntaxKind.PartialKeyword) || s.ParameterList != null) ||
            union.GetMembers().Any(m => m is IFieldSymbol { IsStatic: false } ||
                !m.IsImplicitlyDeclared && (m is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.Conversion } || Reserved(m.Name))) ||
            union.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is Contracts + "UnionAttribute" or "System.Runtime.InteropServices.StructLayoutAttribute"))
            return null;
        var cases = marker.TypeArguments;
        if (cases.Any(t => !ValidCase(t) || !UnionDiscovery.Visible(t, compilation) ||
            SymbolEqualityComparer.Default.Equals(t, union)) ||
            UnionDiscovery.OverlappingCases(csharp, cases[0], cases[1]))
            return null;
        return cases;
    }

    internal static SourceFile Emit(string ns, string name, (string Type, bool Reference)[] cases)
    {
        var code = new StringBuilder("#nullable enable\n");
        if (ns.Length != 0)
            code.AppendLine($"namespace {ns};");
        var tag = cases.Length <= byte.MaxValue ? "byte" : "int";
        code.AppendLine("[global::System.Runtime.CompilerServices.UnionAttribute]")
            .AppendLine($"public readonly partial struct @{name} : global::System.Runtime.CompilerServices.IUnion {{")
            .AppendLine($"private readonly {tag} _tag;")
            .AppendLine("public bool HasValue => _tag != 0;")
            .AppendLine("public object? Value => _tag switch {");
        for (var i = 0; i < cases.Length; i++)
            code.AppendLine($"{i + 1} => _case{i},");
        code.AppendLine("_ => null };");
        for (var i = 0; i < cases.Length; i++)
        {
            var (type, reference) = cases[i];
            var annotation = reference ? "[global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] " : "";
            code.AppendLine($"private readonly {type}{(reference ? "?" : "")} _case{i};")
                .AppendLine($"public @{name}({type} value) {{ this = default;");
            if (reference)
                code.AppendLine("global::System.ArgumentNullException.ThrowIfNull(value);");
            code.AppendLine($"_tag = {i + 1}; _case{i} = value; }}")
                .AppendLine($"public static implicit operator @{name}({type} value) => new(value);")
                .AppendLine($"public bool TryGetValue({annotation}out {type} value) {{ value = _case{i}!; return _tag == {i + 1}; }}");
        }
        code.AppendLine("}");
        return new((ns.Length == 0 ? "" : ns + ".") + name + ".InlineUnion.g.cs", code.ToString());
    }
}
