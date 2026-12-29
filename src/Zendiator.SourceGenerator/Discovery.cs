using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

internal static partial class Discovery
{
    private const string Library = "Zendiator.";
    private static readonly SymbolDisplayFormat Format = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    internal static string Name(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol parameter)
            return parameter.Ordinal == 0 ? "$R" : "$T";
        if (type is INamedTypeSymbol { IsGenericType: true } named && named.TypeArguments.Any(HasParameter))
        {
            var prefix = named.ConstructUnboundGenericType().ToDisplayString(Format);
            return prefix.Substring(0, prefix.LastIndexOf('<')) + "<" + string.Join(",", named.TypeArguments.Select(Name)) + ">";
        }
        return UnionDiscovery.Display(type, Format);
    }

    private static bool HasParameter(ITypeSymbol type) => type is ITypeParameterSymbol ||
        type is INamedTypeSymbol named && named.TypeArguments.Any(HasParameter);

    private static bool Has(ISymbol type, string name) => Attribute(type, name) != null;
    private static AttributeData? Attribute(ISymbol type, string name) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Library + name + "Attribute");

    private static int? Option(AttributeData? attribute, string name) =>
        attribute?.NamedArguments.FirstOrDefault(k => k.Key == name).Value.Value as int?;

    private static IEnumerable<INamedTypeSymbol> Bases(ITypeSymbol type)
    {
        foreach (var implemented in type.AllInterfaces)
            yield return implemented;
        for (var parent = type.BaseType; parent != null; parent = parent.BaseType)
            yield return parent;
    }

    private static bool Implements(ITypeSymbol type, string contract) =>
        type.ToDisplayString().TrimEnd('?') == contract || type.AllInterfaces.Any(i => i.ToDisplayString() == contract);

    private static bool Public(ITypeSymbol type) => type is not INamedTypeSymbol named ||
        named.DeclaredAccessibility == Accessibility.Public &&
        (named.ContainingType == null || Public(named.ContainingType)) && named.TypeArguments.All(Public);

    internal static Message? Notification(GeneratorSyntaxContext ctx, CancellationToken token) =>
        ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, token) is INamedTypeSymbol { IsGenericType: false, IsAbstract: false } type &&
        Implements(type, "Zendiator.INotification") && ctx.SemanticModel.Compilation.IsSymbolAccessibleWithin(type, ctx.SemanticModel.Compilation.Assembly)
            ? MessageOf(type, ctx.SemanticModel.Compilation) : null;

    private static Message MessageOf(ITypeSymbol type, Compilation compilation, INamedTypeSymbol? owner = null, IMethodSymbol? handler = null)
    {
        var bases = Bases(type).ToList();
        var json = bases.FirstOrDefault(t => Has(t, "GenerateRequestJsonPolymorphism"));
        return new(Name(type), type.Name, type.OriginalDefinition.GetDocumentationCommentId(), Traits(type), new(Attributes(type, compilation)),
            Option(Attribute(type, "Notification"), "Strategy"),
            bases.Any(b => b.ContainingNamespace.ToDisplayString() == "Zendiator" && b.Name is "IMultiRequest" or "ISyncMultiRequest"),
            type.IsRefLikeType, Endpoints(type, owner, handler),
            json == null ? null : new JsonRoot(Name(json), json.DeclaringSyntaxReferences.IsEmpty ? null :
                json.TypeKind == TypeKind.Interface ? "interface" : json.IsRecord ? "record" : "class"), Public(type),
            new(type.GetAttributes().Where(a => a.AttributeClass != null).Select(a => Name(a.AttributeClass!))),
            InlineUnions.ValidCase(type));
    }

    private static EquatableArray<string> Traits(ITypeSymbol type)
    {
        var traits = Bases(type).Select(Name).ToList();
        traits.Add(type.IsReferenceType ? "class" : "struct");
        if (type.IsSealed)
            traits.Add("sealed");
        if (type.IsValueType || type is INamedTypeSymbol { IsAbstract: false } named &&
            named.InstanceConstructors.Any(c => c.Parameters.IsEmpty && c.DeclaredAccessibility == Accessibility.Public))
            traits.Add("new");
        if (type.IsUnmanagedType)
            traits.Add("unmanaged");
        return new(traits);
    }

    private static EquatableArray<string> ResponseCases(ITypeSymbol type, Compilation compilation, Message request,
        out EquatableArray<HttpResponse> responses)
    {
        responses = default;
        if (type is INamedTypeSymbol named && type.SpecialType == SpecialType.None)
        {
            var marker = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.UnionAttribute");
            if (type.GetAttributes().Any(a => marker != null && SymbolEqualityComparer.Default.Equals(a.AttributeClass, marker)) ||
                named.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is TypeDeclarationSyntax { Keyword.ValueText: "union" }))
            {
                var cases = named.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public &&
                    c.Parameters.Length == 1 && c.Parameters[0].RefKind is RefKind.None or RefKind.In)
                    .Select(c => c.Parameters[0].Type);
                if (request.Endpoints.Count > 0)
                    responses = new(cases.Select(Response));
                return new(cases.Select(Name));
            }
        }
        if (request.Endpoints.Count > 0 && type.SpecialType != SpecialType.System_Void)
            responses = new(new[] { Response(type) });
        return default;
    }

    private static bool Pure(INamedTypeSymbol type, HashSet<ISymbol> path)
    {
        if (!path.Add(type.OriginalDefinition))
            return false;
        try
        {
            if (type.DeclaringSyntaxReferences.IsEmpty || type.IsAbstract || type.IsRefLikeType || type.BaseType?.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType) ||
                Implements(type, "System.IDisposable") || Implements(type, "System.IAsyncDisposable") ||
                Option(Attribute(type, "Handler") ?? Attribute(type, "Middleware"), "Lifetime") is not null)
                return false;
            var constructors = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).ToArray();
            if (constructors.Length != 1)
                return false;
            bool Safe(ITypeSymbol field) => field.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Decimal
                or SpecialType.System_String || field.TypeKind == TypeKind.Enum ||
                field is INamedTypeSymbol dependency && (Has(dependency, "Middleware") || Has(dependency, "Handler")) && Pure(dependency, path);
            return type.GetMembers().OfType<IFieldSymbol>().All(f => f.IsStatic || f.IsReadOnly && Safe(f.Type))
                && constructors[0].Parameters.All(p => p.Type is INamedTypeSymbol child &&
                    (Has(child, "Handler") || Has(child, "Middleware")) && Pure(child, path));
        }
        finally
        {
            path.Remove(type.OriginalDefinition);
        }
    }

    private static string Dependency(IParameterSymbol parameter)
    {
        if (parameter.Type is not IErrorTypeSymbol { Name: "IZendiator" } ||
            parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not ParameterSyntax { Type: { } syntax })
            return Name(parameter.Type);
        var path = syntax.ToString();
        if (!path.EndsWith(".IZendiator", StringComparison.Ordinal))
        {
            var import = syntax.SyntaxTree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>()
                .FirstOrDefault(u => u.Alias?.Name.Identifier.ValueText == path);
            path = import?.Name?.ToString() ?? "Zendiator.IZendiator";
        }
        if (path.StartsWith("Generated.", StringComparison.Ordinal) && !parameter.ContainingNamespace.IsGlobalNamespace)
            path = parameter.ContainingNamespace.ToDisplayString() + "." + path;
        return path.StartsWith("global::", StringComparison.Ordinal) ? path : "global::" + path;
    }

    private static bool EmptyConstructor(INamedTypeSymbol type)
    {
        for (var current = type; current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            if (current.DeclaringSyntaxReferences.IsEmpty || current.BaseType == null || !current.StaticConstructors.IsEmpty ||
                current.InstanceConstructors.Length != 1 || !current.InstanceConstructors[0].IsImplicitlyDeclared ||
                current.GetMembers().Any(m => m is IFieldSymbol { IsStatic: false } or IMethodSymbol { MethodKind: MethodKind.Destructor }))
                return false;
        }
        return true;
    }

    private static Service Activation(INamedTypeSymbol type, bool isStatic = false)
    {
        var constructors = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).ToArray();
        var ctor = constructors.OrderByDescending(c => c.Parameters.Length).FirstOrDefault();
        var lifetime = Option(Attribute(type, "Handler") ?? Attribute(type, "Middleware"), "Lifetime");
        var shared = isStatic || Pure(type, new(SymbolEqualityComparer.Default));
        return new(Name(type), shared ? null : lifetime ?? 1,
            ctor == null ? default : new(ctor.Parameters.Select(Dependency)), isStatic, type.IsValueType,
            isStatic || ctor != null && !type.IsAbstract, lifetime.HasValue,
            shared && !isStatic && ctor != null ? new(ctor.Parameters.Select(p => Activation((INamedTypeSymbol)p.Type))) : default,
            constructors.Length == 1 && ctor!.Parameters.All(p => !p.IsOptional && p.GetAttributes().IsEmpty),
            Implements(type, "System.IDisposable") || Implements(type, "System.IAsyncDisposable"), Has(type, "ThreadSafeScoped"),
            !shared && lifetime == 1 && EmptyConstructor(type),
            type.Locations.FirstOrDefault(l => l.IsInSource) is { } location ? Issue.At("", "", location) : null);
    }

    private static Cascade? Unwrap(ref ITypeSymbol result, Family family, Compilation compilation)
    {
        if (result is not INamedTypeSymbol { Name: "Cascaded", Arity: 2 or 3 } envelope ||
            envelope.ContainingNamespace.ToDisplayString() != "Zendiator" || envelope.ContainingAssembly.Name != "Zendiator.Abstractions")
            return null;
        result = envelope.TypeArguments[0];
        var messages = new List<FollowUp>();
        for (var i = 1; i < envelope.Arity; i++)
        {
            var item = envelope.TypeArguments[i];
            var type = item is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0] : item.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            var message = MessageOf(type, compilation);
            bool Request(string name) => type.AllInterfaces.Prepend(type).Any(t =>
                t.Name == name && t.ContainingNamespace.ToDisplayString() == "Zendiator");
            var delivery = message.JsonBase != null || Has(type, "GenerateRequestJsonPolymorphism") ? Delivery.Outbox :
                Implements(type, "Zendiator.INotification") ? Delivery.Notification :
                family == Family.Send && Request("ISyncRequest") ? Delivery.SyncRequest :
                Request("IRequest") ? Delivery.Request : Request("ISyncRequest") ? Delivery.SyncRequest : Delivery.Topic;
            messages.Add(new(message, envelope.Arity == 2 ? "Message" : i == 1 ? "First" : "Second", delivery));
        }
        return new(Name(envelope), new(messages));
    }

    internal static IEnumerable<Handler> Handlers(ISymbol symbol, Compilation compilation, CancellationToken token)
    {
        var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
        if (type == null || type.IsUnboundGenericType || type.TypeArguments.Any(HasParameter))
            yield break;
        if (symbol is IMethodSymbol method)
        {
            if (!method.IsStatic || method.Parameters.Length == 0)
                yield break;
            var request = method.Parameters[0].Type;
            var family = Family.Send;
            var result = method.ReturnType;
            if (result is INamedTypeSymbol rt && rt.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks" &&
                rt.Name is "ValueTask" or "Task")
            {
                family = Family.SendAsync;
                result = rt.TypeArguments.FirstOrDefault() ?? compilation.GetSpecialType(SpecialType.System_Void);
            }
            if (result is INamedTypeSymbol stream && stream.Name == "IAsyncEnumerable" && stream.Arity == 1)
            {
                family = Family.Stream;
                result = stream.TypeArguments[0];
            }
            var cascade = Unwrap(ref result, family, compilation);
            if (Implements(request, "Zendiator.INotification"))
                family = family == Family.Send ? Family.Publish : Family.PublishAsync;
            var message = MessageOf(request, compilation, type, method);
            var handler = new Handler(message, family, Name(result), Activation(type, true), method.Name,
                method.OriginalDefinition.GetDocumentationCommentId()!,
                new(method.Parameters.Skip(1).Select(p => Name(p.Type))), new(Attributes(method, compilation)), ResponseCases(result, compilation, message, out var responses), responses, 0, Traits(result),
                ReturnsTask: method.ReturnType.Name == "Task" && family is Family.SendAsync or Family.PublishAsync);
            yield return cascade == null ? ConvertIterator(handler, method, method, compilation, token) : handler with
            {
                Cascade = cascade
            };
            yield break;
        }
        foreach (var contract in type.AllInterfaces)
        {
            if (contract.ContainingNamespace.ToDisplayString() != "Zendiator" || contract.Arity == 0)
                continue;
            var family = contract.Name switch
            {
                "IRequestHandler" => Family.SendAsync,
                "ISyncRequestHandler" => Family.Send,
                "IStreamHandler" or "IStreamSourceHandler" => Family.Stream,
                "INotificationHandler" => Family.PublishAsync,
                "ISyncNotificationHandler" => Family.Publish,
                _ => (Family?)null
            };
            if (family == null)
                continue;
            var member = contract.GetMembers().OfType<IMethodSymbol>().First();
            var implementation = type.FindImplementationForInterfaceMember(member) as IMethodSymbol;
            var args = contract.TypeArguments;
            var result = args.Length > 1 ? args[1] : compilation.GetSpecialType(SpecialType.System_Void);
            var cascade = Unwrap(ref result, family.Value, compilation);
            var order = Attribute(type, "HandlerOrder");
            var message = MessageOf(args[0], compilation, type, implementation);
            var explicitImplementation = implementation?.ExplicitInterfaceImplementations.Length > 0;
            var target = explicitImplementation ? member : implementation ?? member;
            var handler = new Handler(message, family.Value, Name(result), Activation(type), member.Name,
                target.OriginalDefinition.GetDocumentationCommentId()!,
                new(member.Parameters.Skip(1).Select(p => Name(p.Type))), new(Attributes(type, compilation)), ResponseCases(result, compilation, message, out var responses), responses,
                Option(order, "Order") ?? order?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0,
                Traits(result),
                args.Length == 3 ? Name(args[2]) : null,
                Contract: explicitImplementation ? Name(contract) : null,
                ExplicitReceiver: explicitImplementation ? implementation!.ContainingType.OriginalDefinition.GetDocumentationCommentId() : null);
            yield return cascade == null ? ConvertIterator(handler, type, implementation, compilation, token) : handler with
            {
                Cascade = cascade
            };
        }
    }

    private static Handler ConvertIterator(Handler handler, ISymbol target, IMethodSymbol? method, Compilation compilation, CancellationToken token)
    {
        if (handler.Family != Family.Stream || handler.Cursor != null)
            return handler;
        string? reason = "The iterator body is unavailable.";
        var contextFree = false;
        var iterator = method == null ? null : StreamIterator.TryConvert(method, compilation, out reason, out contextFree, token);
        return handler with
        {
            Iterator = iterator,
            IteratorFallbackReason = reason,
            RequirePooledStream = Attribute(target, "Handler")?.NamedArguments.Any(k => k.Key == "RequirePooledStream" && k.Value.Value is true) == true,
            ContextFree = contextFree
        };
    }

    private static IEnumerable<Stage> Attributes(ISymbol symbol, Compilation compilation)
    {
        foreach (var data in symbol.GetAttributes())
        {
            var attribute = data.AttributeClass;
            if (attribute == null)
                continue;
            if (attribute is { Name: "UseMiddlewareAttribute", Arity: 1 } && attribute.ContainingNamespace.ToDisplayString() == "Zendiator" &&
                attribute.TypeArguments[0] is INamedTypeSymbol stage)
                yield return Middleware(stage, null, compilation);
            else if (Attribute(attribute, "Middleware")?.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol meta)
            {
                yield return Middleware(meta, null, compilation) with
                {
                    Config = AttributeExpression(data),
                    ConfigType = Name(attribute)
                };
            }
        }
    }

    private static string AttributeExpression(AttributeData data)
    {
        var expression = "new " + Name(data.AttributeClass!) + "(" + string.Join(", ", data.ConstructorArguments.Select(Constant)) + ")";
        if (data.NamedArguments.Length != 0)
            expression += " { " + string.Join(", ", data.NamedArguments.Select(a => "@" + a.Key + " = " + Constant(a.Value))) + " }";
        return expression;
    }

    private static string Constant(TypedConstant value) =>
        value.Kind == TypedConstantKind.Type && value.Value is ITypeSymbol type ? "typeof(" + Name(type) + ")" :
        value.Kind == TypedConstantKind.Array && !value.IsNull ? "new " + Name(value.Type!) + " { " +
            string.Join(", ", value.Values.Select(Constant)) + " }" :
        value.Kind == TypedConstantKind.Enum ? "(" + Name(value.Type!) + ")" + value.ToCSharpString().Replace(value.Type!.ToDisplayString() + ".", Name(value.Type) + ".") :
        value.ToCSharpString();

    private static EquatableArray<string> Constraints(IEnumerable<ITypeParameterSymbol> parameters)
    {
        var result = new List<string>();
        foreach (var p in parameters)
        {
            var prefix = p.Ordinal == 0 ? "R" : "T";
            result.AddRange(p.ConstraintTypes.Select(c => prefix + Name(c)));
            if (p.HasReferenceTypeConstraint)
                result.Add(prefix + "class");
            if (p.HasValueTypeConstraint)
                result.Add(prefix + "struct");
            if (p.HasConstructorConstraint)
                result.Add(prefix + "new");
            if (p.HasUnmanagedTypeConstraint)
                result.Add(prefix + "unmanaged");
        }
        return new(result);
    }

    private static IEnumerable<INamedTypeSymbol> Hierarchy(INamedTypeSymbol? type)
    {
        for (; type != null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
            yield return type;
    }

    internal static Options Settings(ITypeSymbol type)
    {
        var attribute = Attribute(type, "ZendiatorComposition");
        return new(Name(type), Option(attribute, "ClosedServiceCache") ?? 2,
            attribute?.NamedArguments.Any(p => p.Key == "EmitExecutionPlan" && p.Value.Value is true) == true);
    }

    internal static Stage Middleware(INamedTypeSymbol type, string? predicate, Compilation compilation)
    {
        if (type.IsUnboundGenericType)
            type = type.OriginalDefinition;
        var methods = new List<Callback>();
        foreach (var m in Hierarchy(type).SelectMany(t => t.GetMembers().OfType<IMethodSymbol>()))
        {
            var implementation = m.ExplicitInterfaceImplementations.FirstOrDefault(i => i.ContainingType.Name is "IMiddleware" or "ISyncMiddleware");
            var name = implementation?.Name ?? m.Name;
            if (implementation == null && m.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal) ||
                name is not ("Before" or "BeforeAsync" or "After" or "AfterAsync" or "OnError" or "OnErrorAsync"
                    or "Finally" or "FinallyAsync" or "Invoke" or "InvokeAsync" or "Map" or "MapAsync" or "Accept" or "AcceptAsync"))
                continue;
            var result = m.ReturnType;
            var awaits = result is INamedTypeSymbol n && n.Name is "Task" or "ValueTask" &&
                n.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";
            var noResult = awaits && ((INamedTypeSymbol)result).Arity == 0;
            if (awaits && !noResult)
                result = ((INamedTypeSymbol)result).TypeArguments[0];
            var nullable = result.NullableAnnotation == NullableAnnotation.Annotated ||
                result.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            methods.Add(new(name, m.IsStatic, m.Arity,
                new(m.Parameters.Select(p => (p.RefKind == RefKind.In ? "in " : "") + Name(p.Type))),
                noResult ? "void" : Name(result), awaits, nullable, Implements(result, "System.IDisposable"),
                Implements(result, "System.IAsyncDisposable"), Constraints(m.TypeParameters),
                implementation == null ? null : Name(implementation.ContainingType),
                new(m.Parameters.Select(p => p.Type.SpecialType is not (SpecialType.System_Object or SpecialType.System_String
                    or SpecialType.System_ValueType or SpecialType.System_Enum or SpecialType.System_Delegate or SpecialType.System_MulticastDelegate
                    or >= SpecialType.System_Boolean and <= SpecialType.System_Decimal or SpecialType.System_IntPtr or SpecialType.System_UIntPtr
                    or SpecialType.System_Nullable_T) && !p.Type.IsRefLikeType && p.Type.TypeKind != TypeKind.Enum)),
                new(m.Parameters.Select(p => p.Type.IsReferenceType && p.NullableAnnotation == NullableAnnotation.Annotated)),
                awaits && m.ReturnType.Name == "Task",
                !awaits && name is "Accept" or "Map" && StreamIterator.ContextFreeCallback(m, compilation)));
        }
        return new(Activation(type, methods.All(m => m.Static)), type.OriginalDefinition.GetDocumentationCommentId()!,
            new(methods.OrderByDescending(m => m.Contract != null)), predicate, Constraints(type.TypeParameters));
    }

    private static IEnumerable<ISymbol> Scan(INamespaceOrTypeSymbol scope, Compilation compilation, List<Message> notifications)
    {
        foreach (var member in scope.GetMembers())
        {
            if (member is INamespaceSymbol ns)
            {
                foreach (var entry in Scan(ns, compilation, notifications))
                    yield return entry;
            }
            else if (member is INamedTypeSymbol type && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            {
                if (Has(type, "Handler"))
                    yield return type;
                if (!type.IsGenericType && !type.IsAbstract && Implements(type, "Zendiator.INotification"))
                    notifications.Add(MessageOf(type, compilation));
                foreach (var child in Scan(type, compilation, notifications))
                    yield return child;
            }
            else if (member is IMethodSymbol method && method.IsStatic && Has(method, "Handler") &&
                compilation.IsSymbolAccessibleWithin(method, compilation.Assembly))
                yield return method;
        }
    }

    private static SyntaxNode? ModuleBody(INamedTypeSymbol type, Compilation compilation, CancellationToken token)
    {
        if (!Has(type, "ZendiatorModule") || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            return null;
        var methods = type.GetMembers("Configure").OfType<IMethodSymbol>().Where(m =>
            m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.ReturnsVoid && m.Arity == 0 &&
            m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
            m.Parameters[0].Type.ToDisplayString() == "Zendiator.ZendiatorConfiguration").ToArray();
        if (methods.Length != 1 ||
            methods[0].DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(token) is not MethodDeclarationSyntax declaration ||
            !compilation.ContainsSyntaxTree(declaration.SyntaxTree))
            return null;
        return (SyntaxNode?)declaration.Body ?? declaration.ExpressionBody?.Expression;
    }

    internal static SourceFile? ModuleInterceptor(GeneratorSyntaxContext context, CancellationToken token)
    {
        var call = (InvocationExpressionSyntax)context.Node;
        var model = context.SemanticModel;
        if (model.GetSymbolInfo(call, token).Symbol is not IMethodSymbol { Arity: 1 } method ||
            method.ContainingType.ToDisplayString() != "Zendiator.ZendiatorConfiguration" ||
            method.TypeArguments[0] is not INamedTypeSymbol module || ModuleBody(module, model.Compilation, token) == null ||
            model.GetInterceptableLocation(call, token) is not { } location)
            return null;
        return new("Module" + PooledProducerGeneration.Id(location.Data) + ".g.cs", $$"""
            namespace System.Runtime.CompilerServices
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Method)]
                file sealed class InterceptsLocationAttribute : global::System.Attribute
                {
                    public InterceptsLocationAttribute(int version, string data) { }
                }
            }
            namespace Zendiator.Generated.Interceptors
            {
                file static class ModuleRegistration
                {
                    {{location.GetInterceptsLocationAttributeSyntax()}}
                    internal static void Configure<T>(this global::Zendiator.ZendiatorConfiguration c) => {{Name(module)}}.Configure(c);
                }
            }
            """);
    }

    private static string? Predicate(ExpressionSyntax expression, SemanticModel model, IMethodSymbol? lambda, CancellationToken token)
    {
        string? Read(ExpressionSyntax nested) => Predicate(nested, model, lambda, token);
        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return Read(group.Expression);
            case PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.LogicalNotExpression) && Read(unary.Operand) is { } operand:
                return "!(" + operand + ")";
            case BinaryExpressionSyntax binary when binary.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression &&
                Read(binary.Left) is { } left && Read(binary.Right) is { } right:
                return (binary.IsKind(SyntaxKind.LogicalAndExpression) ? "&(" : "|(") + left + ";" + right + ")";
            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } call
                when model.GetSymbolInfo(access.Expression, token).Symbol is IParameterSymbol parameter &&
                SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, lambda) &&
                model.GetSymbolInfo(call, token).Symbol is IMethodSymbol { Name: "IsAssignableTo" or "HasAttribute", Arity: 1 } method &&
                method.ContainingType.ToDisplayString() == "Zendiator.Route":
                return (method.Name == "IsAssignableTo" ? "A:" : "H:") + Name(method.TypeArguments[0]);
            default:
                return null;
        }
    }

    internal static Composition? Read(GeneratorSyntaxContext context, CancellationToken token)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var semantic = context.SemanticModel;
        if (semantic.GetSymbolInfo(invocation, token).Symbol is not IMethodSymbol root)
            return null;
        var testing = root.ContainingType?.ToDisplayString() == "Zendiator.Testing.ZendiatorTest";
        if (!testing && root.ContainingType?.ToDisplayString() != "Zendiator.ZendiatorServiceCollectionExtensions")
            return null;
        var location = semantic.GetInterceptableLocation(invocation, token);
        if (location == null)
            return null;
        var issues = new List<Issue>();
        var handlers = new List<Handler>();
        var stages = new List<Stage>();
        var notifications = new List<Message>();
        var unions = new List<Union>();
        var selections = new List<UnionSelection>();
        var telemetry = false;
        var pubSub = false;
        var parallel = false;
        var scan = false;
        var selected = false;
        var compilation = semantic.Compilation;
        var marker = root.TypeArguments.FirstOrDefault();
        if (testing && marker is INamedTypeSymbol handler)
        {
            var parameter = invocation.ArgumentList.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "middlewares") ??
                invocation.ArgumentList.Arguments.FirstOrDefault(a => a.NameColon == null);
            if (parameter != null)
            {
                if (parameter.Expression is CollectionExpressionSyntax collection)
                {
                    foreach (var element in collection.Elements)
                        if (element is ExpressionElementSyntax e && semantic.GetTypeInfo(e.Expression, token).Type is INamedTypeSymbol stage)
                            stages.Add(Middleware(stage, null, compilation));
                        else
                            issues.Add(Issue.At("ZEN2000", "Expected a concrete middleware instance.", element.GetLocation()));
                }
                else
                    issues.Add(Issue.At("ZEN2000", "Pass middleware as a collection expression.", parameter.GetLocation()));
            }
            var identifier = PooledProducerGeneration.Id(location.Data).Substring(0, 16);
            return new("Zendiator.Generated.Tests.C" + identifier, Name(handler), 2, false, false,
                new(Handlers(handler, compilation, token)), default, new(stages), default, false,
                location.GetInterceptsLocationAttributeSyntax(), false,
                Issue.At("ZEN2000", "", invocation.GetLocation()), new(issues), Testing: true,
                ExternalMediators: new(ExternalMediators(handler)),
                TestPubSub: compilation.GetTypeByMetadataName("Zendiator.ZendiatorPubSubOptions") != null);
        }
        var options = marker == null || !marker.DeclaringSyntaxReferences.IsEmpty ? null : Settings(marker);
        var uses = new List<MiddlewareUse>();
        var ns = marker == null ? "Zendiator" :
            (marker.ContainingNamespace.IsGlobalNamespace ? "" : marker.ContainingNamespace.ToDisplayString() + ".") +
            "Generated." + marker.Name;
        var config = invocation.ArgumentList.Arguments.Skip(root.ReducedFrom == null ? 1 : 0).FirstOrDefault()?.Expression;
        void Reject(SyntaxNode node, string message) => issues.Add(Issue.At("ZEN2000", message, node.GetLocation()));
        if (config != null && config is not LambdaExpressionSyntax)
            Reject(config, "Use a direct configuration lambda.");
        var modules = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (config is LambdaExpressionSyntax lambda)
            ReadBody(lambda.Body, semantic);

        void ReadBody(SyntaxNode syntax, SemanticModel semantic)
        {
            var expressions = new List<ExpressionSyntax>();
            if (syntax is BlockSyntax body)
            {
                foreach (var statement in body.Statements)
                    if (statement is ExpressionStatementSyntax expression)
                        expressions.Add(expression.Expression);
                    else
                        Reject(statement, "Configuration must contain unconditional registration calls.");
            }
            else if (syntax is ExpressionSyntax expression)
                expressions.Add(expression);
            foreach (var item in expressions)
            {
                if (item is AssignmentExpressionSyntax assignment &&
                    semantic.GetSymbolInfo(assignment.Left, token).Symbol is IPropertySymbol property &&
                    property.ContainingType.ToDisplayString() == "Zendiator.ZendiatorConfiguration")
                {
                    if (property.Name == "PublishStrategy")
                        parallel = semantic.GetConstantValue(assignment.Right, token) is { HasValue: true, Value: 2 };
                    continue;
                }
                if (item is not InvocationExpressionSyntax call ||
                    semantic.GetSymbolInfo(call, token).Symbol is not IMethodSymbol method ||
                    method.ContainingType.ToDisplayString() != "Zendiator.ZendiatorConfiguration")
                {
                    Reject(item, "Unsupported registration. Use ZendiatorConfiguration methods.");
                    continue;
                }
                string? ReadPredicate(ExpressionSyntax? expression)
                {
                    if (expression == null)
                        return null;
                    if (expression is LambdaExpressionSyntax { Body: ExpressionSyntax condition } filter &&
                        Predicate(condition, semantic, semantic.GetSymbolInfo(filter, token).Symbol as IMethodSymbol, token) is { } result)
                        return result;
                    Reject(expression, "Use IsAssignableTo<T>(), HasAttribute<T>(), !, && or || on the route parameter.");
                    return null;
                }

                var type = method.TypeArguments.FirstOrDefault() as INamedTypeSymbol;
                switch (method.Name)
                {
                    case "AddModule" when type != null:
                        if (ModuleBody(type, compilation, token) is not { } moduleBody)
                            Reject(call, $"{type.Name} must be a local [ZendiatorModule] with one public static void Configure(ZendiatorConfiguration) method.");
                        else if (!modules.Add(type))
                            Reject(call, $"Circular module reference to {type.Name}.");
                        else
                        {
                            ReadBody(moduleBody, compilation.GetSemanticModel(moduleBody.SyntaxTree));
                            modules.Remove(type);
                        }
                        break;
                    case "ScanHandlers" when type != null:
                        selected = true;
                        if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
                            scan = true;
                        else
                            handlers.AddRange(Scan(type.ContainingAssembly.GlobalNamespace, compilation, notifications)
                                .SelectMany(s => Handlers(s, compilation, token)));
                        break;
                    case "AddHandler" when type != null:
                        selected = true;
                        if (!Has(type, "Handler"))
                        {
                            var argument = call.Expression.DescendantNodesAndSelf().OfType<GenericNameSyntax>().First().TypeArgumentList.Arguments[0];
                            issues.Add(Issue.At("ZEN0035", "Add [Handler] to " + type.Name + ".", argument.GetLocation()));
                        }
                        else
                            handlers.AddRange(Handlers(type, compilation, token));
                        break;
                    case "AddNotification" when type != null:
                        notifications.Add(MessageOf(type, compilation));
                        break;
                    case "GenerateRequestUnion":
                        var args = call.ArgumentList.Arguments;
                        var key = args.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText is null or "name");
                        if (key == null || semantic.GetConstantValue(key.Expression, token) is not { HasValue: true, Value: string name } ||
                            !InlineUnions.Available(compilation, ns, name))
                        {
                            Reject(call, $"GenerateRequestUnion needs a constant, unused type name in {ns}.");
                            break;
                        }
                        var when = args.FirstOrDefault(a => a != key);
                        selections.Add(new(name, ReadPredicate(when?.Expression)));
                        break;
                    case "RequestUnion" or "NotificationUnion" when type != null:
                        var inline = InlineUnions.Cases(type, compilation);
                        var cases = inline ?? UnionDiscovery.Cases(type, compilation) ?? Array.Empty<ITypeSymbol>();
                        notifications.AddRange(cases.Where(t => Implements(t, "Zendiator.INotification")).Select(t => MessageOf(t, compilation)));
                        unions.Add(new(Name(type), new(cases.Select(Name)), method.Name == "NotificationUnion",
                            type.TypeArguments.Any(t => t.IsReferenceType && t.NullableAnnotation == NullableAnnotation.None),
                            inline != null || UnionDiscovery.HasValue(type), new(cases.Select(t => inline != null || UnionDiscovery.TryGetValue(type, t)))));
                        break;
                    case "UsePubSub":
                        if (compilation.GetTypeByMetadataName("Zendiator.ZendiatorPubSubOptions") == null)
                            Reject(call, "Reference Zendiator.PubSub to use dynamic subscriptions.");
                        else
                            pubSub = true;
                        break;
                    case "UseOpenTelemetry":
                        telemetry = true;
                        break;
                    case "UseMiddleware" or "AddOpenMiddleware":
                        var arguments = call.ArgumentList.Arguments;
                        if (type == null && arguments.FirstOrDefault()?.Expression is TypeOfExpressionSyntax target)
                            type = semantic.GetTypeInfo(target.Type, token).Type as INamedTypeSymbol;
                        if (type == null || type.IsUnboundGenericType && type.Arity is not (1 or 2))
                        {
                            Reject(call, "Use a concrete middleware type or typeof(Middleware<,>).");
                            break;
                        }
                        var predicate = arguments.Count > (method.Name == "UseMiddleware" ? 0 : 1)
                            ? ReadPredicate(arguments.Last().Expression) : null;
                        var definition = type.IsUnboundGenericType ? type.OriginalDefinition : type;
                        var local = !definition.DeclaringSyntaxReferences.IsEmpty && Has(definition, "Middleware") &&
                            SymbolEqualityComparer.Default.Equals(definition, definition.OriginalDefinition);
                        var middleware = local ? null : Middleware(type, predicate, compilation);
                        if (middleware?.Methods.Count == 0)
                            Reject(call, $"{type.Name} has no accessible middleware methods.");
                        else
                            uses.Add(new(Name(definition), predicate, middleware));
                        break;
                    default:
                        Reject(call, "Unknown registration shape.");
                        break;
                }
            }
        }
        return new(ns, marker == null ? null : Name(marker), options?.Cache ?? 2, options?.Plan ?? false,
            telemetry, new(handlers.Distinct()), new(notifications), new(stages), new(unions), scan || !selected,
            location.GetInterceptsLocationAttributeSyntax(), root.ReducedFrom != null,
            Issue.At("ZEN2000", "", invocation.Expression.GetLocation()), new(issues), Uses: new(uses),
            AspNet: compilation.GetTypeByMetadataName("Zendiator.ZendiatorHttp") != null, PubSub: pubSub, UnionSelections: new(selections),
            Parallel: parallel, Registrations: new(Registrations(invocation, root, semantic, token)));
    }
}
