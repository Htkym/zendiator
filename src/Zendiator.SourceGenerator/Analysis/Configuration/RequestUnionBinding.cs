using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Zendiator.SourceGenerator.SymbolUtilities;

namespace Zendiator.SourceGenerator;

internal static class RequestUnionBinding
{
    private const string UnionMarkerName = "System.Runtime.CompilerServices.UnionAttribute";
    private const string UnionInterfaceName = "System.Runtime.CompilerServices.IUnion";
    private const string CompilerGeneratedMarkerName = "System.Runtime.CompilerServices.CompilerGeneratedAttribute";
    private const string GuardName = "Zendiator.Dispatch.ZendiatorRequestUnionGuard";

    internal static (ImmutableArray<ITypeSymbol> Cases, ImmutableHashSet<int>? MetadataMembers, bool IsValid) ReadCases(
        CSharpCompilation compilation, ITypeSymbol? type, InvocationExpressionSyntax registration, string name,
        Func<SemanticModel> allImports, Action<string> reject, CancellationToken ct)
    {
        ImmutableHashSet<int>? metadataMembers = null;
        if (type is INamedTypeSymbol { DeclaringSyntaxReferences.IsEmpty: true })
        {
            var imports = allImports();
            if (RegisteredType(registration, imports, ct) is INamedTypeSymbol imported &&
                HasProducerUnionContract((CSharpCompilation)imports.Compilation, imported))
                metadataMembers = SupportedCaseMembers(imports.Compilation, imported.OriginalDefinition)
                    .Select(method => method.MetadataToken).Where(token => token != 0).ToImmutableHashSet();
        }
        var (cases, valid) = Cases(compilation, type, name, metadataMembers, reject, ct);
        return (cases, metadataMembers, valid);
    }

    private static (ImmutableArray<ITypeSymbol> Cases, bool IsValid) Cases(CSharpCompilation compilation, ITypeSymbol? type, string name,
        ImmutableHashSet<int>? metadataMembers, Action<string> reject, CancellationToken ct)
    {
        string Display(ITypeSymbol symbol) => TypeName(symbol, compilation);
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct, IsRefLikeType: false } union ||
            MarkedHandlerDiscovery.HasOpenShape(union) || !Public(union) ||
            union.AllInterfaces.Any(contract => contract.TypeKind != TypeKind.Interface && QualifiedMetadataName(contract) == UnionInterfaceName))
        {
            reject($"Request union {name} must be a closed public C# named union.");
            return default;
        }

        var namedSource = union.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(ct) is TypeDeclarationSyntax { Keyword.ValueText: "union" });
        if (namedSource ? HasInvalidSourceMarker(compilation, union) : union.DeclaringSyntaxReferences.IsEmpty
                ? metadataMembers == null : !HasProducerUnionContract(compilation, union))
        {
            reject($"Request union {name} must be a C# named union with declared cases.");
            return default;
        }

        var sourceMembers = metadataMembers == null
            ? SupportedCaseMembers(compilation, union.OriginalDefinition).ToImmutableHashSet<IMethodSymbol>(SymbolEqualityComparer.Default)
            : null;
        var valid = true;
        var values = union.GetMembers("Value");
        if (values.Length != 1 || values[0] is not IPropertySymbol
            {
                IsStatic: false, HasUnsupportedMetadata: false, DeclaredAccessibility: Accessibility.Public, RefKind: RefKind.None,
                GetMethod: { DeclaredAccessibility: Accessibility.Public, IsReadOnly: true } getter, SetMethod: null,
                Parameters.Length: 0, Type.SpecialType: SpecialType.System_Object
            } || !IsSupported(getter))
            Reject($"Request union {name} must expose a public read-only instance Value property of type object with a compiler-generated getter or union backing field.");

        var cases = ImmutableArray.CreateBuilder<ITypeSymbol>();
        foreach (var constructor in PublicCaseConstructors(union))
        {
            var parameter = constructor.Parameters[0];
            if (!IsSupported(constructor) || constructor.IsVararg || constructor.HasUnsupportedMetadata ||
                parameter is not { RefKind: RefKind.None, IsParams: false, IsOptional: false, HasUnsupportedMetadata: false })
            {
                Reject($"Request union {name} has an unsupported constructor {constructor.ToDisplayString()}. Cases must use public constructors with one by-value parameter and consistent compiler-generated markers when present.");
                continue;
            }
            var current = parameter.Type;
            if (current is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsRefLikeType: false } ||
                current.NullableAnnotation == NullableAnnotation.Annotated || current.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
                MarkedHandlerDiscovery.HasOpenShape(current) || !Public(current))
            {
                Reject($"Request union {name} case {Display(current)} must be a public nonnullable request class or struct.");
                continue;
            }
            foreach (var previous in cases)
                if (Matches(current, previous) || Matches(previous, current))
                    Reject($"Request union {name} cases {Display(previous)} and {Display(current)} overlap and cannot be dispatched unambiguously.");
            cases.Add(current);
        }
        if (cases.Count == 0 && valid)
            Reject($"Request union {name} must be a C# named union with declared cases.");
        return (cases.ToImmutable(), valid);

        bool IsSupported(IMethodSymbol method) => sourceMembers?.Contains(method.OriginalDefinition) ??
            metadataMembers!.Contains(method.OriginalDefinition.MetadataToken);

        void Reject(string message)
        {
            valid = false;
            reject(message);
        }

        bool Matches(ITypeSymbol from, ITypeSymbol to)
        {
            var conversion = compilation.ClassifyConversion(from, to);
            return conversion.IsImplicit && (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing);
        }
    }

    private static bool HasInvalidSourceMarker(Compilation compilation, INamedTypeSymbol union) =>
        union.GetAttributes().Any(attribute => attribute.AttributeClass is { } type &&
            QualifiedMetadataName(type) == UnionMarkerName &&
            !IsParameterlessAttribute(compilation, union.ContainingAssembly, compilation.GetTypeByMetadataName(UnionMarkerName), attribute));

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

    internal static CSharpCompilation ImportAllMembers(CSharpCompilation compilation) =>
        compilation.WithOptions(compilation.Options.WithMetadataImportOptions(MetadataImportOptions.All));

    private static ITypeSymbol? RegisteredType(InvocationExpressionSyntax call, SemanticModel model, CancellationToken ct) =>
        model.GetSymbolInfo(call, ct).Symbol is IMethodSymbol { Name: "RequestUnion", Arity: 1 } operation ? operation.TypeArguments[0] : null;

    private static bool IsFrameworkCore(AssemblyIdentity identity) => identity.Name switch
    {
        "System.Runtime" => HasPublicKeyToken(identity, "B03F5F7F11D50A3A"),
        "System.Private.CoreLib" => HasPublicKeyToken(identity, "7CEC85D7BEA7798E"),
        _ => false
    };

    private static bool HasPublicKeyToken(AssemblyIdentity identity, string token) =>
        identity.CultureName.Length == 0 && identity.IsStrongName &&
        BitConverter.ToString(identity.PublicKeyToken.ToArray()).Replace("-", "") == token;

    private static TypeSyntax? ParseType(string name) => SyntaxFactory.ParseTypeName(name) is { ContainsDiagnostics: false } syntax &&
        syntax.Span.Length == name.Length ? syntax : null;

    private static string TypeName(ITypeSymbol type, Compilation compilation) =>
        CanonicalSymbolName.Display(type, compilation);

    private static bool SameDynamicAnnotations(ITypeSymbol left, ITypeSymbol right) => (left, right) switch
    {
        (IArrayTypeSymbol a, IArrayTypeSymbol b) => SameDynamicAnnotations(a.ElementType, b.ElementType),
        (INamedTypeSymbol a, INamedTypeSymbol b) =>
            (a.ContainingType == null || b.ContainingType != null && SameDynamicAnnotations(a.ContainingType, b.ContainingType)) &&
            a.TypeArguments.Zip(b.TypeArguments, SameDynamicAnnotations).All(match => match),
        _ => (left is IDynamicTypeSymbol) == (right is IDynamicTypeSymbol)
    };

    private static ITypeSymbol MergeResult(ITypeSymbol inferred, ITypeSymbol[] cases, Compilation compilation)
    {
        var annotation = cases.Select(type => type.NullableAnnotation).FirstOrDefault(value => value != NullableAnnotation.None);
        if (inferred is IDynamicTypeSymbol || inferred.SpecialType == SpecialType.System_Object)
            inferred = cases.All(type => type is IDynamicTypeSymbol)
                ? compilation.DynamicType : compilation.GetSpecialType(SpecialType.System_Object);
        else if (inferred is IArrayTypeSymbol array)
        {
            var element = MergeResult(array.ElementType, cases.Cast<IArrayTypeSymbol>().Select(type => type.ElementType).ToArray(), compilation);
            inferred = compilation.CreateArrayTypeSymbol(element, array.Rank, element.NullableAnnotation);
        }
        else if (inferred is INamedTypeSymbol named)
        {
            var inputs = cases.Cast<INamedTypeSymbol>().ToArray();
            if (named is { IsTupleType: true, TupleElements.Length: >= 2 } &&
                inputs.All(type => type.IsTupleType && type.TupleElements.Length == named.TupleElements.Length))
            {
                var elements = named.TupleElements.Select((element, index) =>
                    MergeResult(element.Type, inputs.Select(type => type.TupleElements[index].Type).ToArray(), compilation)).ToImmutableArray();
                var names = named.TupleElements.Select(element => element.IsExplicitlyNamedTupleElement ? element.Name : null).ToImmutableArray();
                inferred = compilation.CreateTupleTypeSymbol(elements, names, default, elements.Select(type => type.NullableAnnotation).ToImmutableArray());
            }
            else
            {
                var definition = named.ConstructedFrom;
                if (named.ContainingType is { } containing)
                {
                    var merged = (INamedTypeSymbol)MergeResult(containing, inputs.Select(type => type.ContainingType!).ToArray(), compilation);
                    definition = merged.GetTypeMembers(named.Name, named.Arity).Single(type => Same(type.OriginalDefinition, named.OriginalDefinition));
                }
                if (named.Arity != 0)
                {
                    var arguments = named.TypeArguments.Select((argument, index) =>
                        MergeResult(argument, inputs.Select(type => type.TypeArguments[index]).ToArray(), compilation)).ToImmutableArray();
                    definition = definition.Construct(arguments, arguments.Select(type => type.NullableAnnotation).ToImmutableArray());
                }
                inferred = definition;
            }
        }
        return inferred.WithNullableAnnotation(annotation);
    }

    internal sealed record Output(CompositionSelectionModel Composition, CompositionSelectionModel? Rejected, CanonicalSourceFile? File);

    internal static bool IsUnionError(CompositionDiagnosticFact fact) =>
        fact.Key == "UnsupportedGenerationShape" && fact.Anchor.StartsWith("union:", StringComparison.Ordinal);

    private static readonly ImmutableArray<string> NullableBindingWarnings = ImmutableArray.Create(
        "CS8600", "CS8601", "CS8602", "CS8603", "CS8604", "CS8607", "CS8619", "CS8620", "CS8621", "CS8622",
        "CS8631", "CS8634", "CS8644", "CS8645", "CS8714", "CS8766", "CS8767");

    internal static CompositionSelectionCatalog ApplyRejections(ImmutableArray<CompositionSelectionModel> compositions,
        ImmutableArray<(CompositionSelectionModel Composition, CompositionSelectionModel Rejected)> rejections)
    {
        if (rejections.IsEmpty)
            return new(new(compositions));
        return new(new(compositions.Select(composition =>
            rejections.FirstOrDefault(entry => entry.Composition == composition).Rejected ?? composition)));
    }

    internal static Output Bind(CompositionSelectionDiscovery.Binding binding, ImmutableArray<CanonicalRouteFile> candidates,
        ImmutableArray<CompositionSelectionModel> compositions, CSharpCompilation compilation, CancellationToken ct)
    {
        var composition = binding.Model;
        var facts = new List<CompositionDiagnosticFact>();
        if (compositions.Count(other => other.Identity == composition.Identity || other.Key == composition.Key) > 1)
            return new(composition, SuppressedComposition(), null);
        if (composition.GeneratedNamespace is not { } ns)
            return new(composition, RejectedComposition(), null);

        var externs = new EquatableArray<string>(CanonicalSymbolName.Declarations(composition.ExternAliases)
            .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
        var sourceTree = binding.Invocation.SyntaxTree;
        var sourceRoot = sourceTree.GetRoot(ct);
        var imported = ImportAllMembers(compilation);
        imported = imported.WithOptions(imported.Options
            .WithSpecificDiagnosticOptions(compilation.Options.SpecificDiagnosticOptions.RemoveRange(NullableBindingWarnings)));
        var original = compilation.GetSemanticModel(sourceTree);
        var imports = imported.GetSemanticModel(sourceTree);
        var declarations = new List<(RequestUnionDeclaration Union, InvocationExpressionSyntax Registration,
            ImmutableArray<ITypeSymbol> Cases, ImmutableHashSet<int>? MetadataMembers, bool IsValid)>();
        foreach (var union in composition.RequestUnions)
        {
            ct.ThrowIfCancellationRequested();
            if (FindCall(union.Anchor) is not { } registration)
            {
                Reject(union, $"Request union {union.Name} could not be bound to its registration.");
                continue;
            }
            var (cases, metadataMembers, isValid) = ReadCases(compilation, RegisteredType(registration, original, ct), registration,
                union.Name, () => imports, message => Reject(union, message), ct);
            if (!cases.IsDefault)
                declarations.Add((union, registration, cases, metadataMembers, isValid));
        }
        if (declarations.Count == 0)
            return new(composition, RejectedComposition(), null);

        var routes = composition.Pipelines.Where(route => route.Family == BoundDispatchFamily.SendAsync)
            .ToDictionary(route => CanonicalRouteIncremental.Key(composition, route), StringComparer.Ordinal);
        var signatures = candidates.Where(entry => entry.Route.Namespace == ns && entry.File.Api != null && routes.ContainsKey(entry.Route.Key))
            .SelectMany(entry => entry.File.Api!.Methods.Select(method => (Method: method, Route: routes[entry.Route.Key])))
            .ToArray();
        var probe = CanonicalSplitSourceEmitter.Header(Array.Empty<string>());
        probe.Append("namespace ").Append(ns).AppendLine(" {");
        probe.Append(CanonicalSymbolName.Declarations(externs));
        probe.AppendLine("file abstract class Zendiator {");
        foreach (var (method, _) in signatures)
            probe.Append("public abstract ").AppendLine(method);
        probe.AppendLine("void Bind() {");
        var probeIndex = 0;
        foreach (var (union, _, cases, _, _) in declarations)
        {
            Probe(union.Name, union.EmissionName);
            foreach (var type in cases)
                Probe(TypeName(type, compilation), CanonicalSymbolName.Display(type, compilation, preserveOblivious: true));
        }
        probe.AppendLine("; }");
        var tree = ParseProbe("} }");
        var augmented = imported.AddSyntaxTrees(tree);
        var semantic = augmented.GetSemanticModel(tree);
        var configured = augmented.GetSemanticModel(sourceTree);
        var root = tree.GetRoot(ct);
        var mediatorSyntax = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
        var probeMediator = semantic.GetDeclaredSymbol(mediatorSyntax, ct);
        var declarationsByMethod = mediatorSyntax.Members.OfType<MethodDeclarationSyntax>().Zip(signatures,
            (syntax, signature) => (Syntax: syntax, signature.Route)).ToDictionary(entry => entry.Syntax.SpanStart);
        var body = mediatorSyntax.Members.OfType<MethodDeclarationSyntax>().Last().Body!;
        var calls = body.DescendantNodes().OfType<InvocationExpressionSyntax>().ToArray();
        var types = body.Statements.OfType<LocalDeclarationStatementSyntax>().Select(statement => statement.Declaration.Type).ToArray();
        var handler = augmented.GetTypeByMetadataName(ContractNames.Handler);
        var requestContract = handler?.ContainingAssembly.GetTypeByMetadataName(ContractNames.Request);
        var handle = AsyncFrameworkTypes.HandleAsync(handler);
        var valueTask = handle?.ReturnType as INamedTypeSymbol;
        var cancellationToken = handle is { Parameters.Length: 2 } ? handle.Parameters[1].Type as INamedTypeSymbol : null;
        var voidTask = AsyncFrameworkTypes.HandleAsync(handler?.ContainingAssembly.GetTypeByMetadataName(ContractNames.VoidHandler))?.ReturnType;
        var tokenName = FrameworkName(cancellationToken);
        var guard = configured.GetSymbolInfo(binding.Invocation, ct).Symbol?.ContainingAssembly?.GetTypeByMetadataName(GuardName);
        var guardName = guard == null ? null : TypeName(guard, augmented);
        if (guardName != null && !Same(SpeculativeType(guardName, calls[0].SpanStart), guard))
            guardName = null;
        var methods = new List<string>();
        var implementations = new StringBuilder();
        var handlerChecks = new StringBuilder("void BindHandlers() { static void Check<T>(T value) {}\n");
        var checkedCases = new List<(RequestUnionDeclaration Union, string Case, int Route)>();
        var callIndex = 0;
        foreach (var (union, registration, cases, metadataMembers, isValid) in declarations)
        {
            ct.ThrowIfCancellationRequested();
            var before = facts.Count;
            var unionIndex = callIndex++;
            var registered = RegisteredType(registration, configured, ct) as INamedTypeSymbol;
            var (caseSymbols, _) = Cases(augmented, registered, union.Name, metadataMembers, static _ => { }, ct);
            if (registered == null || caseSymbols.IsDefault || caseSymbols.Length != cases.Length)
            {
                Reject(union, $"Request union {union.Name} cannot be named unambiguously in generated C#.");
                callIndex += cases.Length;
                continue;
            }
            if (!ExactType(types[unionIndex], registered))
                Reject(union, $"Request union {union.Name} cannot be named unambiguously in generated C#.");
            else if (probeMediator?.GetMembers("SendAsync").OfType<IMethodSymbol>().Any(method =>
                method is { Arity: 0, Parameters.Length: 2 } && Same(method.Parameters[1].Type, cancellationToken) &&
                augmented.ClassifyConversion(method.Parameters[0].Type, registered).IsIdentity) == true)
                Reject(union, $"Request union {union.Name} already has a typed SendAsync route of its own.");
            var results = new List<(string Case, ITypeSymbol Bound, ITypeSymbol Original, InvocationExpressionSyntax Call, string Handler, int Route)>();
            for (var i = 0; i < cases.Length; i++)
            {
                var type = TypeName(cases[i], compilation);
                var index = callIndex++;
                var call = calls[index];
                if (caseSymbols[i] is not INamedTypeSymbol actual || !ExactType(types[index], actual))
                    Reject(union, $"Request union {union.Name} case {type} cannot be named unambiguously in generated C#.");
                else if (ExactRoute(call, actual) is not { } method)
                    Reject(union, $"Request union {union.Name} case {type} needs its own typed SendAsync handler route in composition {composition.Key}.");
                else if (binding.AsyncHandlers == null ||
                    !binding.AsyncHandlers.TryGetValue(Route(method).Route.Anchor, out var selected) ||
                    selected.BindUnionCase((INamedTypeSymbol)cases[i], method, compilation) is not { } handlerCase)
                    Reject(union, $"Request union {union.Name} case {type} is incompatible with its typed SendAsync handler contract.");
                else if (VerifiedResult(call, method, actual, handlerCase.Contract.ReturnType) is not { } originalResult)
                    Reject(union, $"Request union {union.Name} case {type} has a SendAsync result that cannot be named unambiguously in generated C#.");
                else if (results.FindIndex(previous => !augmented.ClassifyConversion(method.ReturnType, previous.Bound).IsIdentity ||
                    !CompatibleNullability(originalResult, previous.Original)) is var conflict && conflict >= 0)
                {
                    var previous = results[conflict];
                    Reject(union, $"Request union {union.Name} case {type} returns {TypeName(originalResult, compilation)}; case {previous.Case} returns {TypeName(previous.Original, compilation)}. All cases must have the same SendAsync result.");
                }
                else
                    results.Add((type, method.ReturnType, originalResult, call,
                        CanonicalSymbolName.Display(handlerCase.Type, compilation, preserveOblivious: true), Route(method).Syntax.SpanStart));
            }
            if (isValid && facts.Count == before && results.Count != 0)
            {
                if (tokenName == null)
                {
                    Reject(union, $"Request union {union.Name} cannot name the framework System.Threading.CancellationToken unambiguously in generated C#.");
                    continue;
                }
                if (guardName == null)
                {
                    Reject(union, $"Request union {union.Name} cannot name the Zendiator runtime request union guard unambiguously in generated C#.");
                    continue;
                }
                var array = SyntaxFactory.ParseExpression("new[] { " + string.Join(", ", results.Select(result => result.Call)) + " }");
                if (semantic.GetSpeculativeTypeInfo(body.Statements.Last().SpanStart, array, SpeculativeBindingOption.BindAsExpression)
                    .Type is not IArrayTypeSymbol { ElementType: { TypeKind: not TypeKind.Error } inferred })
                {
                    Reject(union, $"Request union {union.Name} cannot infer a common typed SendAsync result.");
                    continue;
                }
                var result = MergeResult(inferred, results.Select(entry => entry.Original).ToArray(), augmented);
                if (SpeculativeType(TypeName(result, augmented), results[0].Call.SpanStart) is not { } rebound ||
                    !IdenticalType(rebound, result) || !SameDynamicAnnotations(rebound, result))
                {
                    Reject(union, $"Request union {union.Name} cannot name the inferred SendAsync result unambiguously.");
                    continue;
                }
                var resultName = CanonicalSymbolName.Display(result, augmented, preserveOblivious: true);
                var unionType = union.EmissionName;
                var signature = $"{resultName} SendAsync({unionType} request, {tokenName} cancellationToken = default)";
                methods.Add(signature + ";");
                implementations.AppendLine($$"""
                    public {{signature}} {
                    {{guardName}}.ThrowIfEmpty(in request);
                    return request.Value switch {
                    """);
                for (var i = 0; i < results.Count; i++)
                {
                    var entry = results[i];
                    var type = cases[i].WithNullableAnnotation(NullableAnnotation.NotAnnotated);
                    implementations.Append(CanonicalSymbolName.Display(type, compilation, preserveOblivious: true))
                        .AppendLine(" item => this.SendAsync(item, cancellationToken),");
                    checkedCases.Add((union, entry.Case, entry.Route));
                    handlerChecks.Append("Check(default(").Append(entry.Handler).AppendLine("));");
                }
                implementations.Append("_ => throw ").Append(guardName).AppendLine(".InvalidCase()\n};\n}");
            }
        }
        if (checkedCases.Count != 0)
        {
            var forwardingTree = ParseProbe(implementations.ToString() + handlerChecks + "} } }");
            var forwarding = imported.AddSyntaxTrees(forwardingTree).GetSemanticModel(forwardingTree);
            var forwardingRoot = forwardingTree.GetRoot(ct);
            var handlerTypes = forwardingRoot.DescendantNodes().OfType<DefaultExpressionSyntax>().Select(expression => expression.Type).ToArray();
            var arms = forwardingRoot.DescendantNodes().OfType<SwitchExpressionArmSyntax>()
                .Where(arm => arm.Expression is InvocationExpressionSyntax).ToArray();
            for (var i = 0; i < checkedCases.Count; i++)
            {
                var (union, type, route) = checkedCases[i];
                if (HasBindingErrors(forwarding, handlerTypes[i]))
                    Reject(union, $"Request union {union.Name} case {type} does not satisfy its SendAsync handler's generic constraints.");
                else if (HasBindingErrors(forwarding, arms[i]) ||
                    forwarding.GetSymbolInfo(arms[i].Expression, ct).Symbol is not IMethodSymbol target ||
                    target.DeclaringSyntaxReferences.FirstOrDefault()?.Span.Start != route)
                    Reject(union, $"Request union {union.Name} case {type} cannot be forwarded to its typed SendAsync handler route.");
            }
        }
        var rejection = RejectedComposition();
        if (rejection != null || methods.Count == 0)
            return new(composition, rejection, null);

        var source = CanonicalSplitSourceEmitter.Header(externs);
        source.Append("namespace ").Append(ns).AppendLine(" { public partial interface IZendiator {");
        foreach (var signature in methods)
            source.AppendLine(signature);
        source.AppendLine("} public sealed partial class Zendiator {");
        source.Append(implementations).AppendLine("} }");
        var file = new CanonicalSourceFile("Zendiator.RequestUnions." + CanonicalSplitSourceEmitter.Id(ns) + ".g.cs", source.ToString())
        {
            Api = new(ns, new(methods), externs)
        };
        return new(composition, null, file);

        CompositionSelectionModel? RejectedComposition() => facts.Count == 0 && !composition.Facts.Any(IsUnionError)
            ? null : SuppressedComposition();

        CompositionSelectionModel SuppressedComposition() => composition with
        {
            Facts = new(composition.Facts.Where(fact => fact.Key != "IncompleteExecutionContract").Concat(facts))
        };

        void Reject(RequestUnionDeclaration union, string message) => facts.Add(new("UnsupportedGenerationShape", union.Anchor, message));
        InvocationExpressionSyntax? FindCall(string anchor) => binding.Sources.TryGetValue(anchor, out var location)
            ? sourceRoot.FindNode(location.SourceSpan, getInnermostNodeForTie: true) as InvocationExpressionSyntax : null;
        SyntaxTree ParseProbe(string suffix) =>
            CSharpSyntaxTree.ParseText(probe.ToString() + suffix, (CSharpParseOptions)sourceTree.Options, cancellationToken: ct);
        void Probe(string type, string spelling)
        {
            var name = "request" + probeIndex++;
            probe.Append(ParseType(type) != null ? spelling : "void").Append(' ').Append(name).AppendLine(" = default!;");
            probe.Append("this.SendAsync(").Append(name).AppendLine(", default);");
        }
        bool HasBindingErrors(SemanticModel model, SyntaxNode node) => model.GetDiagnostics(node.Span, ct)
            .Any(d => d.Severity == DiagnosticSeverity.Error || NullableBindingWarnings.Contains(d.Id));
        bool ExactType(TypeSyntax type, ITypeSymbol actual) => semantic.GetTypeInfo(type, ct).Type is { } bound &&
            IdenticalType(bound, actual) && SameDynamicAnnotations(bound, actual) && !HasBindingErrors(semantic, type);
        ITypeSymbol? SpeculativeType(string name, int position) => ParseType(name) is { } syntax
            ? semantic.GetSpeculativeTypeInfo(position, syntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type : null;
        bool IdenticalType(ITypeSymbol left, ITypeSymbol right) =>
            augmented.ClassifyConversion(left, right).IsIdentity && CompatibleNullability(left, right);

        string? FrameworkName(INamedTypeSymbol? type)
        {
            if (type != null)
            {
                var name = TypeName(type, augmented);
                if (SpeculativeType(name, calls[0].SpanStart) is { } bound && augmented.ClassifyConversion(bound, type).IsIdentity)
                    return name;
            }
            return null;
        }

        IMethodSymbol? ExactRoute(InvocationExpressionSyntax call, INamedTypeSymbol actual)
        {
            if (semantic.GetSymbolInfo(call, ct).Symbol is not IMethodSymbol { MethodKind: MethodKind.Ordinary, IsStatic: false, Parameters.Length: 2 } method ||
                !Same(method.ContainingType, probeMediator) || !MatchesGuardedRequest(augmented, actual, method.Parameters[0].Type) ||
                !Same(method.Parameters[1].Type, cancellationToken) || HasBindingErrors(semantic, call) ||
                method.DeclaringSyntaxReferences.FirstOrDefault() is not { } declaration ||
                !declarationsByMethod.TryGetValue(declaration.Span.Start, out var entry) ||
                FindCall(entry.Route.Anchor) is not { } site || configured.GetSymbolInfo(site, ct).Symbol is not IMethodSymbol operation ||
                CompositionListBinding.RequestType(site, operation, configured, ct) is not { } request)
                return null;
            return (request.IsUnboundGenericType ? Same(request.OriginalDefinition, actual.OriginalDefinition) :
                MatchesGuardedRequest(augmented, actual, request)) ? method : null;
        }

        (MethodDeclarationSyntax Syntax, BoundPipelineModel Route) Route(IMethodSymbol method) =>
            declarationsByMethod[method.DeclaringSyntaxReferences[0].Span.Start];

        ITypeSymbol? VerifiedResult(InvocationExpressionSyntax call, IMethodSymbol method, INamedTypeSymbol actual, ITypeSymbol originalResult)
        {
            var entry = Route(method);
            if (HasBindingErrors(semantic, entry.Syntax.ReturnType))
                return null;
            if (entry.Route.ResultKind == FusionResultKind.Response)
            {
                if (method.ReturnType is not INamedTypeSymbol { TypeArguments.Length: 1 } returns ||
                    !Same(returns.OriginalDefinition, valueTask?.OriginalDefinition))
                    return null;
                var response = returns.TypeArguments[0];
                var requestResponse = actual.AllInterfaces.Where(contract => Same(contract.OriginalDefinition, requestContract))
                    .Select(contract => contract.TypeArguments[0]).FirstOrDefault(type => IdenticalType(type, response));
                if ((!method.IsGenericMethod && MarkedHandlerDiscovery.RegistrationIdentity(response, augmented) != entry.Route.ResultRuntimeIdentity) ||
                    requestResponse == null)
                    return null;
            }
            else if (!Same(method.ReturnType, voidTask))
                return null;
            return ParseType(TypeName(method.ReturnType, augmented)) is { } syntax &&
                semantic.GetSpeculativeTypeInfo(call.SpanStart, syntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type is { } bound &&
                IdenticalType(bound, method.ReturnType) && CompatibleNullability(originalResult, method.ReturnType) &&
                SameDynamicAnnotations(originalResult, method.ReturnType) && SameDynamicAnnotations(bound, method.ReturnType) ? originalResult : null;
        }
    }
}
