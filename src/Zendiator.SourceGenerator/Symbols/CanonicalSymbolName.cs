using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Zendiator.SourceGenerator.SymbolUtilities;

namespace Zendiator.SourceGenerator;

// Assembly/type identity stays in the binding model. Only the available C# reference path changes.
internal static class CanonicalSymbolName
{
    private static readonly ConditionalWeakTable<Compilation, NameScope> Scopes = new();
    private static readonly string[] IntrinsicKeywords = { "dynamic", "var", "nint", "nuint" };

    private static IEnumerable<string> ExternAliases(Compilation compilation) => compilation.References
        .SelectMany(r => r.Properties.Aliases.IsDefaultOrEmpty ? Enumerable.Empty<string>() : r.Properties.Aliases).Where(a => a != "global" &&
            (SyntaxFacts.IsValidIdentifier(a) || SyntaxFacts.GetKeywordKind(a) != SyntaxKind.None))
        .Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal);

    internal static EquatableArray<string> ScopeDirectives(Compilation compilation, string? targetNamespace) =>
        Scope(compilation).Directives(targetNamespace);

    private static NameScope Scope(Compilation compilation) => Scopes.GetValue(compilation, static c => new(c));

    internal static string Identifier(string value) => value is "union" or "closed" or "dynamic" or "var" or "nint" or "nuint" ||
        SyntaxFacts.GetKeywordKind(value) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(value) != SyntaxKind.None ? "@" + value : value;

    internal static string Declarations(IEnumerable<string> directives) =>
        string.Concat(directives.Distinct(StringComparer.Ordinal).Select(d => d + "\n"));

    internal static EquatableArray<string> Directives(CompilationUnitSyntax root, BaseNamespaceDeclarationSyntax ns) => new(
        root.Externs.Concat(ns.Externs).Select(d => d.WithoutTrivia().ToString())
        .Concat(root.Usings.Concat(ns.Usings).Where(ProtectsKeyword).Select(d => d.WithoutTrivia().ToString())).Distinct(StringComparer.Ordinal));

    private static bool ProtectsKeyword(UsingDirectiveSyntax directive) =>
        directive.Alias is { } alias && IntrinsicKeywords.Contains(alias.Name.Identifier.ValueText) &&
        directive.Name?.ToString() == "global::System";

    internal static string ScopeSource(string source)
    {
        if (source.IndexOf("extern alias ", StringComparison.Ordinal) < 0 &&
            source.IndexOf("using @", StringComparison.Ordinal) < 0)
            return source;

        var root = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();
        var externs = root.Externs;
        var usings = root.Usings.Where(ProtectsKeyword).ToArray();
        if (externs.Count == 0 && usings.Length == 0 || root.Members.Any(member => member is not BaseNamespaceDeclarationSyntax))
            return source;

        root = root.RemoveNodes(externs.Cast<SyntaxNode>().Concat(usings), SyntaxRemoveOptions.KeepLeadingTrivia)!;
        return root.ReplaceNodes(root.Members.OfType<BaseNamespaceDeclarationSyntax>(), (ns, _) =>
        {
            var aliases = new HashSet<string>(ns.Members.SelectMany(m => m.DescendantNodesAndSelf())
                .OfType<AliasQualifiedNameSyntax>().Where(n => n.Alias.Identifier.Text != "global")
                .Select(n => n.Alias.Identifier.ValueText), StringComparer.Ordinal);
            var tokens = new HashSet<string>(ns.Members.SelectMany(m => m.DescendantTokens())
                .Where(t => IntrinsicKeywords.Contains(t.Text)).Select(t => t.Text), StringComparer.Ordinal);
            return ns.AddExterns(externs.Where(d => aliases.Contains(d.Identifier.ValueText) || tokens.Contains(d.Identifier.ValueText)).Select(Clean).ToArray())
                .AddUsings(usings.Where(d => tokens.Contains(d.Alias!.Name.Identifier.ValueText)).Select(Clean).ToArray());
        }).ToFullString();

        static T Clean<T>(T directive) where T : SyntaxNode =>
            directive.WithoutTrivia().WithLeadingTrivia(SyntaxFactory.LineFeed).WithTrailingTrivia(SyntaxFactory.LineFeed);
    }

    internal static string Display(ITypeSymbol type, Compilation compilation, IReadOnlyDictionary<ITypeParameterSymbol, string>? parameters = null,
        bool preserveOblivious = false)
    {
        if (!preserveOblivious)
            return DisplayParts(type, compilation, parameters);

        var referenceAnnotations = ReferenceAnnotations(type).Distinct().ToArray();
        if (!referenceAnnotations.Contains(NullableAnnotation.None))
            return DisplayParts(type, compilation, parameters);
        if (referenceAnnotations.Length == 1)
            return Oblivious(DisplayParts(type, compilation, parameters));
        return DisplayMixedAnnotations(type, compilation, parameters);
    }

    internal static string DisplayService(INamedTypeSymbol type, Compilation compilation, IReadOnlyDictionary<ITypeParameterSymbol, string>? parameters = null)
    {
        var service = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        return !type.IsUnboundGenericType && ReferenceAnnotations(service, containing: true).Contains(NullableAnnotation.None)
            ? DisplayMixedAnnotations(service, compilation, parameters)
            : DisplayParts(service, compilation, parameters);
    }

    private static IEnumerable<NullableAnnotation> ReferenceAnnotations(ITypeSymbol type, bool containing = false)
    {
        if (!containing && type.IsReferenceType)
            yield return type.NullableAnnotation;
        var parts = type switch
        {
            IArrayTypeSymbol array => new[] { array.ElementType }.AsEnumerable(),
            INamedTypeSymbol named => named.TypeArguments.AsEnumerable(),
            _ => Enumerable.Empty<ITypeSymbol>()
        };
        foreach (var annotation in parts.SelectMany(part => ReferenceAnnotations(part)))
            yield return annotation;
        if (type is INamedTypeSymbol { ContainingType: { } container })
            foreach (var annotation in ReferenceAnnotations(container, containing: true))
                yield return annotation;
    }

    private static string Oblivious(string text) => "\n#nullable disable annotations\n" + text + "\n#nullable enable annotations\n";

    private static string DisplayMixedAnnotations(ITypeSymbol type, Compilation compilation,
        IReadOnlyDictionary<ITypeParameterSymbol, string>? parameters)
    {
        string Part(ITypeSymbol part) => Display(part, compilation, parameters, preserveOblivious: true);
        if (type is IArrayTypeSymbol array)
        {
            var ranks = new StringBuilder();
            ITypeSymbol element = array;
            do
            {
                var dimension = (IArrayTypeSymbol)element;
                var rank = "[" + new string(',', dimension.Rank - 1) + "]";
                ranks.Append(dimension.NullableAnnotation == NullableAnnotation.None ? Oblivious(rank) : rank);
                element = dimension.ElementType;
            } while (element is IArrayTypeSymbol { NullableAnnotation: not NullableAnnotation.Annotated });
            if (array.NullableAnnotation == NullableAnnotation.Annotated)
                ranks.Append('?');
            return Part(element) + ranks;
        }
        if (type is not INamedTypeSymbol named)
            return DisplayParts(type, compilation, parameters);
        if (named is { IsTupleType: true, TupleElements.Length: >= 2 })
            return "(" + string.Join(", ", named.TupleElements.Select(element =>
                Part(element.Type) + (element.IsExplicitlyNamedTupleElement ? " " + Identifier(element.Name) : ""))) + ")";
        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return Part(named.TypeArguments[0]) + "?";
        return Named(named, containing: false);

        string Named(INamedTypeSymbol current, bool containing)
        {
            var oblivious = !containing && current.IsReferenceType && current.NullableAnnotation == NullableAnnotation.None;
            var name = current.ContainingType == null
                ? DisplayParts(current.Arity == 0 ? current.WithNullableAnnotation(NullableAnnotation.NotAnnotated) :
                    current.ConstructUnboundGenericType(), compilation, parameters)
                : Identifier(current.Name);
            if (current.Arity != 0)
            {
                if (current.ContainingType == null)
                    name = name.Substring(0, name.LastIndexOf('<'));
                name += "<" + string.Join(", ", current.TypeArguments.Select(Part)) + (oblivious ? Oblivious(">") : ">");
            }
            else if (oblivious)
                name = Oblivious(name);
            if (current.ContainingType is { } container)
                name = Named(container, containing: true) + "." + name;
            return !containing && current.IsReferenceType && current.NullableAnnotation == NullableAnnotation.Annotated ? name + "?" : name;
        }
    }

    private static string DisplayParts(ITypeSymbol type, Compilation compilation,
        IReadOnlyDictionary<ITypeParameterSymbol, string>? parameters)
    {
        var parts = type.ToDisplayParts(TypeFormat);
        var text = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Symbol is ITypeParameterSymbol parameter && parameters != null && parameters.TryGetValue(parameter, out var replacement))
            {
                text.Append(replacement);
                continue;
            }
            if (part.ToString() == "global" && i + 1 < parts.Length && parts[i + 1].ToString() == "::")
            {
                // Each qualified named type, including a nested generic argument, has its own prefix.
                var named = parts.Skip(i + 2).Select(p => p.Symbol).OfType<INamedTypeSymbol>().FirstOrDefault();
                var alias = named == null || named.TypeKind == TypeKind.Error ? null : Scope(compilation).Path(named).Alias;
                text.Append(alias == null ? "global" : Identifier(alias));
            }
            else if (part.Kind == SymbolDisplayPartKind.Keyword &&
                part.Symbol is INamedTypeSymbol { SpecialType: SpecialType.System_IntPtr or SpecialType.System_UIntPtr } nativeInteger)
            {
                var path = Scope(compilation).Path(nativeInteger.NativeIntegerUnderlyingType ?? nativeInteger);
                text.Append(path.Intrinsic ?? ((path.Alias == null ? "global" : Identifier(path.Alias)) + "::System." + nativeInteger.MetadataName));
            }
            else if (part.Kind is SymbolDisplayPartKind.NamespaceName or SymbolDisplayPartKind.TypeParameterName or
                SymbolDisplayPartKind.ClassName or SymbolDisplayPartKind.StructName or SymbolDisplayPartKind.InterfaceName or
                SymbolDisplayPartKind.DelegateName or SymbolDisplayPartKind.EnumName or SymbolDisplayPartKind.FieldName or
                SymbolDisplayPartKind.RecordClassName or SymbolDisplayPartKind.RecordStructName)
                text.Append(Identifier(part.ToString().TrimStart('@')));
            else
                text.Append(part.ToString());
        }
        return text.ToString();
    }

    private sealed class NameScope
    {
        private readonly Compilation _compilation;
        private readonly string[] _aliases;
        private readonly string[] _externs;
        private readonly HashSet<string> _globalShadows = new(StringComparer.Ordinal);
        private readonly Lazy<(SemanticModel Model, int Position)> _binding;
        private readonly ConcurrentDictionary<INamedTypeSymbol, (string? Alias, string? Intrinsic)> _paths = new(SymbolEqualityComparer.Default);

        internal NameScope(Compilation compilation)
        {
            _compilation = compilation;
            _aliases = ExternAliases(compilation).ToArray();
            _externs = _aliases.Select(alias => "extern alias " + Identifier(alias) + ";").ToArray();
            foreach (var tree in compilation.SyntaxTrees)
            {
                SemanticModel? semantic = null;
                foreach (var directive in ((CompilationUnitSyntax)tree.GetRoot()).Usings)
                {
                    if (directive.GlobalKeyword.RawKind == 0)
                        continue;
                    if (directive.Alias is { } alias)
                        _globalShadows.Add(alias.Name.Identifier.ValueText);
                    else if (directive.Name is { } name &&
                        (semantic ??= compilation.GetSemanticModel(tree)).GetSymbolInfo(name).Symbol is INamespaceOrTypeSymbol imported)
                        CollectShadows(imported, _globalShadows);
                }
            }
            _binding = new(BindScope);
        }

        internal EquatableArray<string> Directives(string? targetNamespace) => new(_externs.Concat(
            Protections(targetNamespace).Concat(Protections("Zendiator.Generated.Interceptors")).Distinct(StringComparer.Ordinal)));

        private IEnumerable<string> Protections(string? targetNamespace)
        {
            var shadowed = new HashSet<string>(_globalShadows, StringComparer.Ordinal);
            var current = _compilation.GlobalNamespace;
            CollectShadows(current, shadowed);
            if (targetNamespace != null)
                foreach (var part in targetNamespace.Split('.'))
                {
                    var child = current.GetMembers(part.TrimStart('@')).OfType<INamespaceSymbol>().FirstOrDefault();
                    if (child == null)
                        break;
                    CollectShadows(child, shadowed);
                    current = child;
                }
            return IntrinsicKeywords.Where(keyword => shadowed.Contains(keyword) && !_aliases.Contains(keyword, StringComparer.Ordinal))
                .Select(keyword => "using @" + keyword + " = global::System;");
        }

        private static void CollectShadows(INamespaceOrTypeSymbol scope, HashSet<string> shadowed)
        {
            foreach (var keyword in IntrinsicKeywords)
                if (!scope.GetTypeMembers(keyword, 0).IsEmpty)
                    shadowed.Add(keyword);
        }

        private (SemanticModel Model, int Position) BindScope()
        {
            const string ns = "Zendiator.Generated.__ZendiatorNames";
            var text = "namespace " + ns + " { " + Declarations(_externs) + Declarations(Protections(ns)) +
                "file class Probe { void Bind() { dynamic first = null!; var second = 1; } } }";
            var options = (CSharpParseOptions?)_compilation.SyntaxTrees.FirstOrDefault()?.Options;
            var tree = CSharpSyntaxTree.ParseText(text, options);
            return (_compilation.AddSyntaxTrees(tree).GetSemanticModel(tree), text.IndexOf("dynamic first", StringComparison.Ordinal));
        }

        internal (string? Alias, string? Intrinsic) Path(INamedTypeSymbol type) => _paths.GetOrAdd(type.OriginalDefinition, FindPath);

        private (string? Alias, string? Intrinsic) FindPath(INamedTypeSymbol definition)
        {
            var name = QualifiedMetadataName(definition);
            if (name == null)
                return default;
            var chain = new Stack<string>();
            for (var type = definition; type != null; type = type.ContainingType)
                chain.Push(Identifier(type.Name) + (type.Arity == 0 ? "" : "<" + new string(',', type.Arity - 1) + ">"));
            var ns = NamespaceName(definition.ContainingNamespace, static n => Identifier(n.Name));
            var path = (ns.Length == 0 ? "" : ns + ".") + string.Join(".", chain);
            if (Binds("global::" + path))
                return default;

            foreach (var alias in _aliases)
                if (ResolvesUniquely(alias, name, definition, _compilation) && Binds(Identifier(alias) + "::" + path))
                    return (alias, null);

            var intrinsic = definition.SpecialType switch
            {
                SpecialType.System_IntPtr => "nint",
                SpecialType.System_UIntPtr => "nuint",
                _ => null
            };
            return intrinsic != null && Binds(intrinsic) ? (null, intrinsic) : default;

            bool Binds(string spelling)
            {
                var (model, position) = _binding.Value;
                var symbol = model.GetSpeculativeTypeInfo(position, SyntaxFactory.ParseTypeName(spelling), SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
                return symbol is INamedTypeSymbol { TypeKind: not TypeKind.Error } bound &&
                    (Same(bound.OriginalDefinition, definition) ||
                        bound.ContainingAssembly.Identity.Equals(definition.ContainingAssembly.Identity) &&
                        QualifiedMetadataName(bound.OriginalDefinition) == name) &&
                    bound.SpecialType == definition.SpecialType;
            }
        }
    }

    private static bool ResolvesUniquely(string alias, string name, INamedTypeSymbol definition, Compilation compilation)
    {
        var found = false;
        foreach (var reference in compilation.References)
        {
            if (reference.Properties.Aliases.IsDefaultOrEmpty || !reference.Properties.Aliases.Contains(alias) ||
                compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly)
                continue;
            var resolved = assembly.GetTypeByMetadataName(name) ?? assembly.ResolveForwardedType(name);
            if (resolved == null)
                continue;
            // Every definition exposed by the alias group must be this exact type. Forwarded
            // copies of the same definition are harmless; same-name types in other assemblies are not.
            if (!SymbolUtilities.Same(resolved.OriginalDefinition, definition))
                return false;
            found = true;
        }
        return found;
    }
}
