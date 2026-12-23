using System;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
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
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var solution = document.Project.Solution;
        var ct = context.CancellationToken;
        if (!CanChange(document) || await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model)
            return;
        var root = await model.SyntaxTree.GetRootAsync(ct).ConfigureAwait(false);
        foreach (var diagnostic in context.Diagnostics)
        {
            if (diagnostic.Id != "ZEN2001" || diagnostic.Location.SourceTree != model.SyntaxTree ||
                root.FindToken(diagnostic.Location.SourceSpan.Start).Parent?.FirstAncestorOrSelf<InvocationExpressionSyntax>() is not { } call ||
                RouteCall.Missing(model, call, ct) is not { } route || route.Name.Span != diagnostic.Location.SourceSpan ||
                !SymbolEqualityComparer.Default.Equals(route.Receiver.ContainingAssembly, model.Compilation.Assembly) ||
                route.Request.IsFileLocal || !IsClosed(route.Request) ||
                !model.Compilation.IsSymbolAccessibleWithin(route.Request, model.Compilation.Assembly))
                continue;

            var handlerName = route.Contract.Name switch
            {
                "INotification" when route.Name.Identifier.ValueText == "Publish" => "ISyncNotificationHandler",
                "IStreamRequest" => "IStreamHandler",
                _ => route.Contract.Name + "Handler"
            };
            var args = route.Contract.TypeArguments.Insert(0, route.Request.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
            var handler = model.Compilation.GetTypeByMetadataName("Zendiator." + handlerName + "`" + args.Length)?.Construct(args.ToArray());
            if (handler == null)
                continue;
            var existing = model.Compilation.GetSymbolsWithName(static _ => true, SymbolFilter.Type, ct).OfType<INamedTypeSymbol>()
                .Where(t => !t.IsAbstract && t.AllInterfaces.Contains(handler, SymbolEqualityComparer.Default))
                .Take(2).ToArray();
            if (existing.Length > 1)
                continue;
            var candidate = existing.FirstOrDefault();
            if (candidate != null && (candidate.IsFileLocal || !IsClosed(candidate) ||
                !model.Compilation.IsSymbolAccessibleWithin(candidate, model.Compilation.Assembly)))
                continue;
            var handlerType = candidate?.ToDisplayString(Display) ?? "global::" + NamespacePrefix(route.Request) + route.Request.Name + "Handler";
            var changed = await CreateAsync(document.Project, model.Compilation, route.Receiver, route.Request, handler, candidate,
                handlerType, ct).ConfigureAwait(false);
            if (changed == null)
                continue;
            var title = candidate == null ? "Generate handler for " + route.Request.Name : "Register " + candidate.Name;
            context.RegisterCodeFix(CodeAction.Create(title, _ =>
                Task.FromResult(solution.Workspace.CurrentSolution == solution ? changed : solution.Workspace.CurrentSolution),
                "Zendiator.GenerateHandler"), diagnostic);
        }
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

    private static async Task<Solution?> CreateAsync(Project project, Compilation compilation, INamedTypeSymbol receiver,
        INamedTypeSymbol request, INamedTypeSymbol handler, INamedTypeSymbol? candidate, string handlerType, CancellationToken ct)
    {
        var solution = project.Solution;
        var registration = await RegistrationAsync(project, compilation, receiver, candidate, ct).ConfigureAwait(false);
        if (!registration.Found)
            return null;
        var declaration = candidate == null ? null : UnmarkedDeclaration(candidate, compilation, ct);
        if (candidate != null && declaration == null &&
            (!candidate.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Zendiator.HandlerAttribute") ||
             registration.Lambda == null))
            return null;
        var edits = new SyntaxNode?[] { declaration, registration.Lambda }.OfType<SyntaxNode>();
        foreach (var group in edits.GroupBy(node => node.SyntaxTree))
        {
            if (solution.GetDocument(group.Key) is not { } doc || !CanChange(doc))
                return null;
            var root = await group.Key.GetRootAsync(ct).ConfigureAwait(false);
            var result = root.ReplaceNodes(group, (original, current) => original is TypeDeclarationSyntax type
                ? AddAttribute(type, (TypeDeclarationSyntax)current)
                : Register((LambdaExpressionSyntax)current, handlerType));
            solution = solution.WithDocumentSyntaxRoot(doc.Id, result);
        }
        if (candidate != null)
            return solution;
        var name = request.Name + "Handler";
        if (!solution.Workspace.CanApplyChange(ApplyChangesKind.AddDocument) ||
            compilation.GetTypeByMetadataName(NamespacePrefix(request) + name) != null ||
            project.Documents.Any(d => d.Name.Equals(name + ".cs", StringComparison.OrdinalIgnoreCase)))
            return null;
        var ns = request.ContainingNamespace.IsGlobalNamespace ? "" : "namespace " + request.ContainingNamespace.ToDisplayString() + ";\n\n";
        var method = handler.GetMembers().OfType<IMethodSymbol>().Single(m => m.MethodKind == MethodKind.Ordinary);
        var parameter = method.Parameters[0];
        var modifier = parameter.RefKind == RefKind.In ? "in " : request.IsRefLikeType ? "scoped " : "";
        var content = $$"""
            {{ns}}[global::Zendiator.HandlerAttribute]
            internal sealed class {{name}} : {{handler.ToDisplayString(Display)}}
            {
                public {{method.ReturnType.ToDisplayString(Display)}} {{method.Name}}({{modifier}}{{parameter.Type.ToDisplayString(Display)}} request, global::System.Threading.CancellationToken cancellationToken)
                {
                    throw new global::System.NotImplementedException();
                }
            }

            """;
        return solution.AddDocument(DocumentId.CreateNewId(project.Id), name + ".cs", SourceText.From(content, Encoding.UTF8));
    }

    private static async Task<(bool Found, LambdaExpressionSyntax? Lambda)> RegistrationAsync(Project project, Compilation compilation,
        INamedTypeSymbol receiver, INamedTypeSymbol? candidate, CancellationToken ct)
    {
        var target = receiver.ContainingNamespace.ToDisplayString();
        bool found = false;
        LambdaExpressionSyntax? registration = null;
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
                if (target != (marker == null ? "Zendiator" : NamespacePrefix(marker) + "Generated." + marker.Name))
                    continue;
                if (found)
                    return default;
                found = true;
                if (call.ArgumentList.Arguments.LastOrDefault()?.Expression is not LambdaExpressionSyntax lambda)
                    continue;
                var selection = lambda.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Select(i => model.GetSymbolInfo(i, ct).Symbol).OfType<IMethodSymbol>()
                    .Where(m => m.Name is "AddHandler" or "ScanHandlers" &&
                        m.ContainingType.ToDisplayString() == "Zendiator.ZendiatorConfiguration").ToArray();
                if (selection.Length != 0 && !selection.Any(m => m.Name == "ScanHandlers"
                    ? SymbolEqualityComparer.Default.Equals(m.TypeArguments[0].ContainingAssembly, compilation.Assembly)
                    : SymbolEqualityComparer.Default.Equals(m.TypeArguments[0], candidate)))
                    registration = lambda;
            }
        }
        return (found, registration);
    }

    private static LambdaExpressionSyntax Register(LambdaExpressionSyntax lambda, string handler)
    {
        var parameter = lambda is SimpleLambdaExpressionSyntax simple
            ? simple.Parameter : ((ParenthesizedLambdaExpressionSyntax)lambda).ParameterList.Parameters.Single();
        var block = lambda.Block ?? Block(ExpressionStatement(lambda.ExpressionBody!));
        var statement = ParseStatement(parameter.Identifier.Text + ".AddHandler<" + handler + ">();");
        return lambda.WithExpressionBody(null).WithBlock(block.AddStatements(statement)).WithAdditionalAnnotations(Formatter.Annotation);
    }
}
