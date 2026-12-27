using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

internal static class UnionDiscovery
{
    private const string UnionMarkerName = "System.Runtime.CompilerServices.UnionAttribute";
    private const string UnionInterfaceName = "System.Runtime.CompilerServices.IUnion";
    private const string CompilerGeneratedMarkerName = "System.Runtime.CompilerServices.CompilerGeneratedAttribute";
    private static readonly ConditionalWeakTable<Compilation, Compilation> Imported = new();

    internal static string Display(ITypeSymbol type, SymbolDisplayFormat format)
    {
        var name = type.ToDisplayString(format);
        if (name.IndexOf("nint", StringComparison.Ordinal) < 0 && name.IndexOf("nuint", StringComparison.Ordinal) < 0)
            return name;
        return string.Concat(type.ToDisplayParts(format).Select(part => part switch
        {
            { Kind: SymbolDisplayPartKind.Keyword, Symbol: INamedTypeSymbol { SpecialType: SpecialType.System_IntPtr } } => "global::System.IntPtr",
            { Kind: SymbolDisplayPartKind.Keyword, Symbol: INamedTypeSymbol { SpecialType: SpecialType.System_UIntPtr } } => "global::System.UIntPtr",
            _ => part.ToString()
        }));
    }

    internal static bool Matches(EquatableArray<string> cases, string request)
    {
        if (cases.Contains(request))
            return true;
        if (!NeedsNormalization(request) && !cases.Any(NeedsNormalization))
            return false;
        var normalized = Normalize(request);
        return cases.Any(item => Normalize(item) == normalized);
    }

    internal static bool EquivalentResults(IEnumerable<string> results)
    {
        using var types = results.GetEnumerator();
        if (!types.MoveNext())
            return false;
        var first = types.Current;
        string? normalized = null;
        while (types.MoveNext())
            if (types.Current != first && Normalize(types.Current) != (normalized ??= Normalize(first)))
                return false;
        return true;
    }

    private static bool NeedsNormalization(string name) => name.IndexOf('(') >= 0 || name.IndexOf("dynamic", StringComparison.Ordinal) >= 0;

    private static string Normalize(string name) => NeedsNormalization(name)
        ? new CaseRewriter().Visit(SyntaxFactory.ParseTypeName(name))!.ToString()
        : name;

    private sealed class CaseRewriter : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitTupleElement(TupleElementSyntax node) =>
            base.VisitTupleElement(node.WithIdentifier(default).WithType(node.Type.WithoutTrailingTrivia()));

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
            node.Identifier.Text == "dynamic" && node.Parent is not (QualifiedNameSyntax or AliasQualifiedNameSyntax)
                ? SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.ObjectKeyword)).WithTriviaFrom(node)
                : base.VisitIdentifierName(node);
    }

    internal static bool HasValue(INamedTypeSymbol union) =>
        union.GetMembers("HasValue").OfType<IPropertySymbol>().Any(p => p is
        {
            IsStatic: false, Parameters.Length: 0, Type.SpecialType: SpecialType.System_Boolean,
            GetMethod.DeclaredAccessibility: Accessibility.Public
        });

    internal static bool TryGetValue(INamedTypeSymbol union, ITypeSymbol type) =>
        union.GetMembers("TryGetValue").OfType<IMethodSymbol>().Any(m => m is
        {
            IsStatic: false, Arity: 0, DeclaredAccessibility: Accessibility.Public,
            ReturnType.SpecialType: SpecialType.System_Boolean, Parameters.Length: 1
        } && m.Parameters[0].RefKind == RefKind.Out && Same(m.Parameters[0].Type, type));

    internal static IReadOnlyList<ITypeSymbol>? Cases(ITypeSymbol type, Compilation compilation)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct, IsRefLikeType: false, SpecialType: SpecialType.None } union ||
            union.IsUnboundGenericType || compilation is not CSharpCompilation csharp)
            return default;
        var source = union.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is TypeDeclarationSyntax { Keyword.ValueText: "union" });
        if (source)
        {
            if (union.GetAttributes().Any(a => a.AttributeClass is { } marker && QualifiedMetadataName(marker) == UnionMarkerName &&
                !IsParameterlessAttribute(compilation, union.ContainingAssembly, compilation.GetTypeByMetadataName(UnionMarkerName), a)))
                return default;
        }
        else if (!union.AllInterfaces.Any(i => QualifiedMetadataName(i) == UnionInterfaceName) ||
                 !HasProducerUnionContract(csharp, union))
            return default;
        var values = union.GetMembers("Value");
        if (!Visible(union, compilation) || values.Length != 1 || values[0] is not IPropertySymbol
            {
                IsStatic: false, HasUnsupportedMetadata: false, DeclaredAccessibility: Accessibility.Public, RefKind: RefKind.None,
                GetMethod: { DeclaredAccessibility: Accessibility.Public, IsReadOnly: true } getter, SetMethod: null,
                Parameters.Length: 0, Type.SpecialType: SpecialType.System_Object
            })
            return default;
        var members = SupportedCaseMembers(compilation, union.OriginalDefinition).ToArray();
        var inline = HasValue(union) && PublicCaseConstructors(union).All(c => TryGetValue(union, c.Parameters[0].Type));
        if (!inline && !members.Contains(getter.OriginalDefinition, SymbolEqualityComparer.Default))
        {
            if (!union.DeclaringSyntaxReferences.IsEmpty || compilation.GetMetadataReference(union.ContainingAssembly) is not { } reference)
                return default;
            var all = Imported.GetValue(compilation, static c => c.WithOptions(c.Options.WithMetadataImportOptions(MetadataImportOptions.All)));
            if (all.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol producer ||
                producer.GetTypeByMetadataName(QualifiedMetadataName(union)) is not { } definition ||
                !SupportedCaseMembers(all, definition).Any(m => m.MethodKind == MethodKind.PropertyGet && m.MetadataToken == getter.MetadataToken))
                return default;
        }
        var cases = new List<ITypeSymbol>();
        foreach (var constructor in PublicCaseConstructors(union))
        {
            if (!members.Contains(constructor.OriginalDefinition, SymbolEqualityComparer.Default) ||
                constructor.IsVararg || constructor.HasUnsupportedMetadata || constructor.Parameters[0] is not
                {
                    RefKind: RefKind.None, IsParams: false, IsOptional: false, HasUnsupportedMetadata: false,
                    Type: INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsRefLikeType: false } current
                } || current.NullableAnnotation == NullableAnnotation.Annotated ||
                current.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T || !Visible(current, compilation) ||
                cases.Any(previous => OverlappingCases(csharp, current, previous)))
                return default;
            cases.Add(current);
        }
        return cases;
    }

    internal static bool OverlappingCases(CSharpCompilation compilation, ITypeSymbol left, ITypeSymbol right)
    {
        static bool Overlaps(Conversion c) => c.IsImplicit && (c.IsIdentity || c.IsReference || c.IsBoxing);
        return Overlaps(compilation.ClassifyConversion(left, right)) || Overlaps(compilation.ClassifyConversion(right, left));
    }

    private static bool Same(ISymbol? left, ISymbol? right) => SymbolEqualityComparer.Default.Equals(left, right);

    private static string QualifiedMetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType != null)
            return QualifiedMetadataName(type.ContainingType) + "+" + type.MetadataName;
        return type.ContainingNamespace.IsGlobalNamespace
            ? type.MetadataName
            : type.ContainingNamespace.ToDisplayString() + "." + type.MetadataName;
    }

    internal static bool Visible(ITypeSymbol type, Compilation compilation) => type switch
    {
        IDynamicTypeSymbol => true,
        IArrayTypeSymbol array => Visible(array.ElementType, compilation),
        INamedTypeSymbol { TupleUnderlyingType: { } tuple } => Visible(tuple, compilation),
        INamedTypeSymbol named => named.DeclaredAccessibility == Accessibility.Public &&
            Same(compilation.GetTypeByMetadataName(QualifiedMetadataName(named)), named.OriginalDefinition) &&
            (named.ContainingType == null || Visible(named.ContainingType, compilation)) &&
            named.TypeArguments.All(argument => Visible(argument, compilation)),
        _ => false
    };

    private static IEnumerable<IMethodSymbol> PublicCaseConstructors(INamedTypeSymbol union) =>
        union.InstanceConstructors.Where(constructor => constructor is { DeclaredAccessibility: Accessibility.Public, Parameters.Length: 1 });

    private static IEnumerable<IMethodSymbol> SupportedCaseMembers(Compilation compilation, INamedTypeSymbol union)
    {
        var producer = union.ContainingAssembly;
        var core = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        var marker = producer.GetTypeByMetadataName(CompilerGeneratedMarkerName) ?? core?.GetTypeByMetadataName(CompilerGeneratedMarkerName);
        var source = !union.DeclaringSyntaxReferences.IsEmpty;
        var hasBackingField = union.GetMembers("<Value>k__BackingField").Any(member => member is IFieldSymbol
        {
            DeclaredAccessibility: Accessibility.Private, IsStatic: false, IsReadOnly: true, Type.SpecialType: SpecialType.System_Object
        });
        var synthesizesMarker = source && marker is { TypeKind: TypeKind.Class } && IsAttribute(compilation, marker) &&
            marker.InstanceConstructors.Any(constructor => constructor is { Parameters.Length: 0, IsVararg: false } &&
                compilation.IsSymbolAccessibleWithin(constructor, producer));
        var getters = union.GetMembers("Value").OfType<IPropertySymbol>().Select(property => property.GetMethod).OfType<IMethodSymbol>()
            .Where(getter => hasBackingField || HasCompilerGeneratedMarker(getter));
        var constructors = PublicCaseConstructors(union).ToArray();
        var hasConstructorMarkers = constructors.Any(constructor => HasSynthesizedMarker(constructor) || constructor.GetAttributes().Any(attribute =>
            attribute.AttributeClass is { } type && QualifiedMetadataName(type) == CompilerGeneratedMarkerName));
        return getters.Concat(hasConstructorMarkers ? constructors.Where(HasCompilerGeneratedMarker) : constructors);

        bool HasCompilerGeneratedMarker(IMethodSymbol method) => HasSynthesizedMarker(method) ||
            method.GetAttributes().Any(attribute => attribute.NamedArguments.IsEmpty &&
                IsParameterlessAttribute(compilation, producer, marker, attribute));
        bool HasSynthesizedMarker(IMethodSymbol method) => synthesizesMarker && method.IsImplicitlyDeclared;
    }

    private static bool IsParameterlessAttribute(Compilation compilation, IAssemblySymbol producer, INamedTypeSymbol? marker, AttributeData attribute)
    {
        return marker is { TypeKind: TypeKind.Class } && Same(attribute.AttributeClass, marker) &&
            attribute.AttributeConstructor is { Parameters.Length: 0, IsVararg: false } constructor &&
            attribute.ConstructorArguments.IsEmpty && compilation.IsSymbolAccessibleWithin(constructor, producer) && IsAttribute(compilation, marker);
    }

    private static bool IsAttribute(Compilation compilation, INamedTypeSymbol marker)
    {
        var attributeBase = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly?.GetTypeByMetadataName("System.Attribute");
        for (var type = marker.BaseType; type != null; type = type.BaseType)
            if (Same(type, attributeBase))
                return true;
        return false;
    }

    private static bool HasProducerUnionContract(CSharpCompilation compilation, INamedTypeSymbol union)
    {
        var producer = union.ContainingAssembly;
        var module = union.ContainingModule;
        var references = module.ReferencedAssemblies.Zip(module.ReferencedAssemblySymbols,
            (identity, assembly) => (Identity: identity, Assembly: assembly)).ToArray();
        var modern = references.Any(reference => IsFrameworkCore(reference.Identity) && reference.Identity.Version.Major >= 11);
        var providers = references.Where(reference => !IsFrameworkCore(reference.Identity))
            .Select(reference => reference.Assembly).ToArray();
        var attributes = union.GetAttributes().Where(attribute =>
            attribute.AttributeClass is { } type && QualifiedMetadataName(type) == UnionMarkerName).ToArray();
        if (attributes.Length == 0)
            return false;

        var matchedContracts = 0;
        var pairedContracts = 0;
        foreach (var contract in union.AllInterfaces)
        {
            if (contract.TypeKind != TypeKind.Interface || QualifiedMetadataName(contract) != UnionInterfaceName)
                continue;
            var contractProviders = providers.Where(provider => Same(Exposed(provider, UnionInterfaceName), contract)).ToArray();
            if (!Same(Resolve(UnionInterfaceName, contractProviders), contract))
                continue;
            var markerProviders = contractProviders.Where(provider => Exposed(provider, UnionMarkerName) != null).ToArray();
            var marker = Resolve(UnionMarkerName, markerProviders.Length == 0 ? providers : markerProviders);
            if (!attributes.All(attribute => IsParameterlessAttribute(compilation, producer, marker, attribute)))
                continue;
            matchedContracts++;
            if (markerProviders.Any(provider => Same(Exposed(provider, UnionMarkerName), marker)))
                pairedContracts++;
        }
        return (pairedContracts == 0 ? matchedContracts : pairedContracts) == 1;

        INamedTypeSymbol? Resolve(string name, IAssemblySymbol[] external)
        {
            if (producer.GetTypeByMetadataName(name) is { } local && Same(local.ContainingAssembly, producer))
                return Accessible(local) ? local : null;
            return modern
                ? Unique(references.Where(reference => IsFrameworkCore(reference.Identity) && reference.Identity.Version.Major >= 11 &&
                        IsFrameworkCore(reference.Assembly.Identity))
                    .Select(reference => Exposed(reference.Assembly, name))
                    .Where(type => type == null || IsFrameworkCore(type.ContainingAssembly.Identity)))
                : Unique(external.Select(provider => Exposed(provider, name)));
        }

        bool Accessible(INamedTypeSymbol type) =>
            type.TypeKind != TypeKind.Error && compilation.IsSymbolAccessibleWithin(type, producer);

        INamedTypeSymbol? Exposed(IAssemblySymbol assembly, string name)
        {
            var type = assembly.GetTypeByMetadataName(name) ?? assembly.ResolveForwardedType(name);
            return type is { TypeKind: TypeKind.Error } || type != null && Accessible(type) ? type : null;
        }

        static INamedTypeSymbol? Unique(IEnumerable<INamedTypeSymbol?> types)
        {
            INamedTypeSymbol? found = null;
            foreach (var type in types)
            {
                if (type == null)
                    continue;
                if (type.TypeKind == TypeKind.Error || found != null && !Same(found, type))
                    return null;
                found = type;
            }
            return found;
        }
    }

    private static bool IsFrameworkCore(AssemblyIdentity identity) => identity.Name switch
    {
        "System.Runtime" => HasPublicKeyToken(identity, "B03F5F7F11D50A3A"),
        "System.Private.CoreLib" => HasPublicKeyToken(identity, "7CEC85D7BEA7798E"),
        _ => false
    };

    private static bool HasPublicKeyToken(AssemblyIdentity identity, string token) =>
        identity.CultureName.Length == 0 && identity.IsStrongName &&
        BitConverter.ToString(identity.PublicKeyToken.ToArray()).Replace("-", "") == token;

}
