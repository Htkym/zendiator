using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using Zendiator.Tooling;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using static Zendiator.CodeFixes.MissingHandlerAttributeCodeFixProvider;

namespace Zendiator.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(GenerateHandlerCodeFixProvider)), Shared]
public sealed class GenerateHandlerCodeFixProvider : CodeFixProvider
{
    private static readonly SymbolDisplayFormat Display = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create("ZEN2001");
    public override FixAllProvider GetFixAllProvider() => new HandlerFixAllProvider();

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var project = context.Document.Project;
        var (changed, title) = await ApplyAsync(project, context.Diagnostics, context.CancellationToken).ConfigureAwait(false);
        if (title != null)
            context.RegisterCodeFix(HandlerFixAllProvider.Action(project.Solution, changed, title, "Zendiator.GenerateHandler"), context.Diagnostics);
    }

    internal static async Task<(Solution Solution, string? Title)> ApplyAsync(Project project, ImmutableArray<Diagnostic> diagnostics, CancellationToken ct)
    {
        var solution = project.Solution;
        if (await project.GetCompilationAsync(ct).ConfigureAwait(false) is not { } compilation)
            return (solution, null);
        var registrations = await RegistrationsAsync(project, compilation, ct).ConfigureAwait(false);
        var types = compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, ct).OfType<INamedTypeSymbol>().ToArray();
        var methods = types.SelectMany(t => t.GetMembers().OfType<IMethodSymbol>()).Where(m =>
            m is { IsStatic: true, MethodKind: MethodKind.Ordinary, Arity: 0, Parameters.Length: > 0 } &&
            (m.Name is "Handle" or "HandleAsync" || Marked(m))).ToLookup(m => m.Parameters[0].Type, SymbolEqualityComparer.Default);
        var marked = types.Cast<ISymbol>().Concat(methods.SelectMany(g => g)).Where(Marked).ToArray();
        var pending = new List<(Selection Target, ISymbol? Added, bool Scan, Action Apply)>();
        var declarations = new HashSet<MemberDeclarationSyntax>();
        var additions = new Dictionary<LambdaExpressionSyntax, HashSet<string>>();
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? title = null;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Id != "ZEN2001" || diagnostic.Location.SourceTree is not { } tree ||
                project.GetDocument(tree) is not { } document || !CanChange(document))
                continue;
            var model = compilation.GetSemanticModel(tree);
            var root = await tree.GetRootAsync(ct).ConfigureAwait(false);
            if (root.FindToken(diagnostic.Location.SourceSpan.Start).Parent?.FirstAncestorOrSelf<InvocationExpressionSyntax>() is not { } call ||
                RouteCall.Missing(model, call, ct) is not { } route || route.Name.Span != diagnostic.Location.SourceSpan ||
                !SymbolEqualityComparer.Default.Equals(route.Receiver.ContainingAssembly, compilation.Assembly) ||
                route.Request.IsFileLocal || !IsClosed(route.Request) ||
                !compilation.IsSymbolAccessibleWithin(route.Request, compilation.Assembly) ||
                !registrations.TryGetValue(route.Receiver.ContainingNamespace.ToDisplayString(), out var selection) || selection == null)
                continue;

            var handlerName = route.Contract.Name switch
            {
                "INotification" when route.Name.Identifier.ValueText == "Publish" => "ISyncNotificationHandler",
                "IStreamRequest" => "IStreamHandler",
                _ => route.Contract.Name + "Handler"
            };
            var args = route.Contract.TypeArguments.Insert(0, route.Request.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
            var handler = compilation.GetTypeByMetadataName("Zendiator." + handlerName + "`" + args.Length)?.Construct(args.ToArray());
            if (handler == null)
                continue;
            var signature = handler.GetMembers().OfType<IMethodSymbol>().Single(m => m.MethodKind == MethodKind.Ordinary);
            var matches = types.Where(t => !t.IsAbstract && t.AllInterfaces.Contains(handler, SymbolEqualityComparer.Default))
                .Cast<ISymbol>().Concat(methods[route.Request].Where(m => Matches(m, signature))).Take(2).ToArray();
            if (matches.Length > 1)
                continue;

            var candidate = matches.FirstOrDefault();
            MemberDeclarationSyntax? mark = null;
            string? entry = null;
            var label = "Register " + candidate?.Name;
            if (candidate is IMethodSymbol method)
            {
                if (!compilation.IsSymbolAccessibleWithin(method, compilation.Assembly) || method.ContainingType.IsGenericType ||
                    method.ContainingType.IsFileLocal || method.DeclaringSyntaxReferences.Length != 1 ||
                    method.DeclaringSyntaxReferences[0].GetSyntax(ct) is not MethodDeclarationSyntax declaration)
                    continue;
                if (!Marked(method))
                    mark = declaration;
                if (!selection.LocalScan)
                {
                    if (route.Request.IsRefLikeType || !SymbolEqualityComparer.Default.Equals(route.Request.ContainingAssembly, compilation.Assembly) ||
                        marked.Any(s => !SymbolEqualityComparer.Default.Equals(s, method) && !selection.Handlers.Contains(s)))
                        continue;
                    label = "Scan handlers in " + compilation.AssemblyName;
                    entry = "ScanHandlers<" + route.Request.ToDisplayString(Display) + ">()";
                }
            }
            else
            {
                var type = candidate as INamedTypeSymbol;
                if (type != null)
                {
                    if (type.IsFileLocal || !IsClosed(type) || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
                        continue;
                    if (!Marked(type) && (mark = UnmarkedDeclaration(type, compilation, ct)) == null)
                        continue;
                }
                if (!selection.LocalScan && (type == null || !selection.Handlers.Contains(type)))
                {
                    var handlerType = type?.ToDisplayString(Display) ?? "global::" + NamespacePrefix(route.Request) + route.Request.Name + "Handler";
                    entry = "AddHandler<" + handlerType + ">()";
                }
            }
            if (entry != null && (selection.Lambda == null || project.GetDocument(selection.Lambda.SyntaxTree) is not { } startup || !CanChange(startup)) ||
                mark != null && (project.GetDocument(mark.SyntaxTree) is not { } owner || !CanChange(owner)))
                continue;
            if (candidate != null && mark == null && entry == null)
                continue;
            var added = candidate == null ? handler : mark != null ? candidate : null;
            if (added != null)
                selection.NewHandlers.Add(added);
            pending.Add((selection, added, candidate is IMethodSymbol && !selection.LocalScan, () =>
            {
                if (candidate == null)
                {
                    var name = route.Request.Name + "Handler";
                    var filename = name + ".cs";
                    if (!solution.Workspace.CanApplyChange(ApplyChangesKind.AddDocument) ||
                        compilation.GetTypeByMetadataName(NamespacePrefix(route.Request) + name) != null ||
                        project.Documents.Any(d => d.Name.Equals(filename, StringComparison.OrdinalIgnoreCase)))
                        return;
                    var content = Skeleton(route.Request, handler, signature, name);
                    if (files.TryGetValue(filename, out var other) && other != content)
                        return;
                    files[filename] = content;
                    label = "Generate handler for " + route.Request.Name;
                }
                if (mark != null)
                    declarations.Add(mark);
                if (entry != null)
                {
                    if (!additions.TryGetValue(selection.Lambda!, out var entries))
                        additions[selection.Lambda!] = entries = new HashSet<string>();
                    entries.Add(entry);
                }
                title = label;
            }
            ));
        }
        foreach (var (target, added, scan, apply) in pending)
        {
            if (scan && pending.Any(p => p.Added != null && !target.NewHandlers.Contains(p.Added)))
                continue;
            if (added != null && registrations.Values.Any(s => s == null || s.LocalScan && !s.NewHandlers.Contains(added)))
                continue;
            apply();
        }
        foreach (var group in declarations.Cast<SyntaxNode>().Concat(additions.Keys).GroupBy(n => n.SyntaxTree))
        {
            var root = await group.Key.GetRootAsync(ct).ConfigureAwait(false);
            var result = root.ReplaceNodes(group, (original, current) => original is LambdaExpressionSyntax lambda
                ? Register((LambdaExpressionSyntax)current, additions[lambda])
                : AddAttribute((MemberDeclarationSyntax)original, (MemberDeclarationSyntax)current));
            solution = solution.WithDocumentSyntaxRoot(project.GetDocument(group.Key)!.Id, result);
        }
        foreach (var file in files)
            solution = solution.AddDocument(DocumentId.CreateNewId(project.Id), file.Key, SourceText.From(file.Value, Encoding.UTF8));
        return (solution, title);
    }

    private static bool Marked(ISymbol symbol) => symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Zendiator.HandlerAttribute");

    private static bool Matches(IMethodSymbol method, IMethodSymbol signature)
    {
        if (!Marked(method) && method.Name != signature.Name || method.ReturnsByRef || method.ReturnsByRefReadonly ||
            method.Parameters[0].RefKind is not (RefKind.In or RefKind.None) || method.Parameters.Skip(1).Any(p => p.RefKind != RefKind.None))
            return false;
        return SymbolEqualityComparer.Default.Equals(method.ReturnType, signature.ReturnType) ||
            method.ReturnType is INamedTypeSymbol { Name: "Task" } task && task.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks" &&
            signature.ReturnType is INamedTypeSymbol { Name: "ValueTask" } expected &&
            Enumerable.SequenceEqual(task.TypeArguments, expected.TypeArguments, SymbolEqualityComparer.Default);
    }

    private static bool IsClosed(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol or IErrorTypeSymbol => false,
        IArrayTypeSymbol array => IsClosed(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.All(IsClosed) && (named.ContainingType == null || IsClosed(named.ContainingType)),
        _ => true
    };

    private static string NamespacePrefix(INamedTypeSymbol type) => type.ContainingNamespace.IsGlobalNamespace
        ? "" : type.ContainingNamespace.ToDisplayString() + ".";

    private static string Skeleton(INamedTypeSymbol request, INamedTypeSymbol handler, IMethodSymbol method, string name)
    {
        var ns = request.ContainingNamespace.IsGlobalNamespace ? "" : "namespace " + request.ContainingNamespace.ToDisplayString() + ";\n\n";
        var parameter = method.Parameters[0];
        var modifier = parameter.RefKind == RefKind.In ? "in " : request.IsRefLikeType ? "scoped " : "";
        return $$"""
            {{ns}}[global::Zendiator.HandlerAttribute]
            internal sealed class {{name}} : {{handler.ToDisplayString(Display)}}
            {
                public {{method.ReturnType.ToDisplayString(Display)}} {{method.Name}}({{modifier}}{{parameter.Type.ToDisplayString(Display)}} request, global::System.Threading.CancellationToken cancellationToken)
                {
                    throw new global::System.NotImplementedException();
                }
            }

            """;
    }

    private sealed class Selection(LambdaExpressionSyntax? lambda)
    {
        private readonly HashSet<ISymbol> modules = new(SymbolEqualityComparer.Default);
        private bool scan;
        private bool local;
        internal LambdaExpressionSyntax? Lambda => lambda;
        internal HashSet<ISymbol> Handlers { get; } = new(SymbolEqualityComparer.Default);
        internal HashSet<ISymbol> NewHandlers { get; } = new(SymbolEqualityComparer.Default);
        internal bool LocalScan => local || !scan && Handlers.Count == 0;

        internal bool Read(SyntaxNode body, Compilation compilation, CancellationToken ct)
        {
            var model = compilation.GetSemanticModel(body.SyntaxTree);
            foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddModule" or "ScanHandlers" or "AddHandler" } ||
                    model.GetSymbolInfo(call, ct).Symbol is not IMethodSymbol { Arity: 1 } method ||
                    method.ContainingType.ToDisplayString() != "Zendiator.ZendiatorConfiguration" ||
                    method.TypeArguments[0] is not INamedTypeSymbol type)
                    continue;
                if (method.Name == "AddHandler")
                    Handlers.Add(type);
                else if (method.Name == "ScanHandlers")
                {
                    scan = true;
                    local |= SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);
                }
                else
                {
                    if (!modules.Add(type) || Registration.ModuleBody(type, compilation, ct) is not { } nested || !Read(nested, compilation, ct))
                        return false;
                    modules.Remove(type);
                }
            }
            return true;
        }
    }

    private static async Task<Dictionary<string, Selection?>> RegistrationsAsync(Project project, Compilation compilation, CancellationToken ct)
    {
        var registrations = new Dictionary<string, Selection?>();
        foreach (var doc in project.Documents)
        {
            var tree = await doc.GetSyntaxTreeAsync(ct).ConfigureAwait(false);
            if (tree == null)
                continue;
            var root = await tree.GetRootAsync(ct).ConfigureAwait(false);
            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddZendiator" })
                    continue;
                var model = compilation.GetSemanticModel(tree);
                if (model.GetSymbolInfo(call, ct).Symbol is not IMethodSymbol method ||
                    method.ContainingType.ToDisplayString() != "Zendiator.ZendiatorServiceCollectionExtensions")
                    continue;
                var marker = method.TypeArguments.FirstOrDefault() as INamedTypeSymbol;
                var target = marker == null ? "Zendiator" : NamespacePrefix(marker) + "Generated." + marker.Name;
                var lambda = call.ArgumentList.Arguments.LastOrDefault()?.Expression as LambdaExpressionSyntax;
                var selection = new Selection(lambda);
                registrations[target] = registrations.ContainsKey(target) || lambda != null && !selection.Read(lambda.Body, compilation, ct)
                    ? null : selection;
            }
        }
        return registrations;
    }

    private static LambdaExpressionSyntax Register(LambdaExpressionSyntax lambda, IEnumerable<string> entries)
    {
        var parameter = lambda is SimpleLambdaExpressionSyntax simple
            ? simple.Parameter : ((ParenthesizedLambdaExpressionSyntax)lambda).ParameterList.Parameters.Single();
        var block = lambda.Block ?? Block(ExpressionStatement(lambda.ExpressionBody!));
        var statements = entries.OrderBy(e => e, StringComparer.Ordinal).Select(e => ParseStatement(parameter.Identifier.Text + "." + e + ";"));
        return lambda.WithExpressionBody(null).WithBlock(block.AddStatements(statements.ToArray())).WithAdditionalAnnotations(Formatter.Annotation);
    }
}
