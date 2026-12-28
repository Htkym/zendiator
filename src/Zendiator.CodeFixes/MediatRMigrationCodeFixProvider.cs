using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using static Zendiator.CodeFixes.MediatRMigrationAnalyzer;

namespace Zendiator.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MediatRMigrationCodeFixProvider)), Shared]
public sealed class MediatRMigrationCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create("ZEN2003");

    public override FixAllProvider GetFixAllProvider() =>
        FixAllProvider.Create((context, document, diagnostics) => RewriteAsync(document, diagnostics, context.CancellationToken));

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var original = context.Document.Project.Solution;
        var changed = await RewriteAsync(context.Document, context.Diagnostics, context.CancellationToken).ConfigureAwait(false);
        if (changed != null)
            context.RegisterCodeFix(CodeAction.Create("Migrate MediatR to Zendiator", ct =>
                Task.FromResult(original.Workspace.CurrentSolution == original ? changed.Project.Solution : original.Workspace.CurrentSolution),
                "Zendiator.MigrateMediatR"), context.Diagnostics);
    }

    private static async Task<Document?> RewriteAsync(Document document, ImmutableArray<Diagnostic> diagnostics, CancellationToken ct)
    {
        if (!MissingHandlerAttributeCodeFixProvider.CanChange(document) ||
            await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model ||
            !diagnostics.Any(d => d.Id == "ZEN2003" && d.Location.SourceTree == model.SyntaxTree))
            return null;
        var root = await model.SyntaxTree.GetRootAsync(ct).ConfigureAwait(false);
        var updated = new Migration(model, ct).Visit(root)!;
        if (root == updated)
            return null;
        return document.WithSyntaxRoot(updated.RemoveNodes(updated.GetAnnotatedNodes(Remove), SyntaxRemoveOptions.KeepExteriorTrivia)!);
    }

    private static readonly SyntaxAnnotation Remove = new();
    private static readonly SyntaxAnnotation ValueResult = new();

    private sealed class Migration(SemanticModel model, CancellationToken ct) : CSharpSyntaxRewriter
    {
        private const string ValueTaskName = "global::System.Threading.Tasks.ValueTask";

        public override SyntaxNode? VisitUsingDirective(UsingDirectiveSyntax node)
        {
            if (!IsImport(node, model, ct))
                return base.VisitUsingDirective(node);
            if (node.Alias == null && node.Parent!.ChildNodes().OfType<UsingDirectiveSyntax>().Any(other =>
                other.Alias == null && other.GlobalKeyword.RawKind == node.GlobalKeyword.RawKind &&
                other.Name?.ToString() is "Zendiator" or "global::Zendiator"))
                return node.WithAdditionalAnnotations(Remove);
            return node.WithName(ParseName(node.Name is AliasQualifiedNameSyntax ? "global::Zendiator" : "Zendiator").WithTriviaFrom(node.Name!));
        }

        public override SyntaxNode? Visit(SyntaxNode? node)
        {
            if (node is NameSyntax name)
            {
                var simple = name is QualifiedNameSyntax qualified ? qualified.Right : name as SimpleNameSyntax;
                if (simple != null && Target(simple.Identifier.ValueText) is { } target &&
                    IsContract(model.GetSymbolInfo(name, ct).Symbol as INamedTypeSymbol))
                {
                    SimpleNameSyntax replacement = simple is GenericNameSyntax generic
                        ? GenericName(Identifier(target), (TypeArgumentListSyntax)Visit(generic.TypeArgumentList)!)
                        : IdentifierName(target);
                    return QualifiedName(ParseName("global::Zendiator"), replacement).WithTriviaFrom(name);
                }
            }
            if (node is not TypeDeclarationSyntax { BaseList: not null } type || node is InterfaceDeclarationSyntax)
                return base.Visit(node);
            var result = (TypeDeclarationSyntax)base.Visit(node)!;
            if (model.GetDeclaredSymbol(type, ct) is not { IsAbstract: false } symbol)
                return result;
            if (NeedsMarker(symbol, type, "Handler"))
                result = MissingHandlerAttributeCodeFixProvider.AddAttribute(type, result);
            if (NeedsMarker(symbol, type, "Middleware"))
            {
                var marker = AttributeList(SingletonSeparatedList(Attribute(ParseName("global::Zendiator.MiddlewareAttribute"))));
                result = result.WithoutLeadingTrivia().AddAttributeLists(marker).WithLeadingTrivia(result.GetLeadingTrivia())
                    .WithAdditionalAnnotations(Formatter.Annotation);
            }
            return result;
        }

        private bool NeedsMarker(INamedTypeSymbol symbol, TypeDeclarationSyntax type, string marker)
        {
            if (symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Zendiator." + marker + "Attribute"))
                return false;
            foreach (var reference in symbol.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(ct) is not TypeDeclarationSyntax { BaseList: { } bases })
                    continue;
                var semantic = reference.SyntaxTree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(reference.SyntaxTree);
                foreach (var entry in bases.Types)
                {
                    if (semantic.GetTypeInfo(entry.Type, ct).Type is not INamedTypeSymbol contract || !IsContract(contract))
                        continue;
                    if (marker == "Middleware" ? contract.Name == "IPipelineBehavior" :
                        contract.Name is "IRequestHandler" or "INotificationHandler" or "IStreamRequestHandler")
                        return reference.SyntaxTree == type.SyntaxTree && reference.Span == type.Span;
                }
            }
            return false;
        }

        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            var updated = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
            if (node.Identifier.ValueText != "Handle" || model.GetDeclaredSymbol(node, ct) is not { } method ||
                HandlerContract(method) is not { } contract)
                return updated;
            var pipeline = contract.Name == "IPipelineBehavior";
            var response = updated.ReturnType.DescendantNodesAndSelf().OfType<GenericNameSyntax>()
                .FirstOrDefault(g => g.Identifier.ValueText == "Task")?.TypeArgumentList.Arguments[0].ToString();
            if (response == null && method.ReturnType is INamedTypeSymbol { Arity: 1 } task)
                response = task.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var valueTask = ParseTypeName(response == null ? ValueTaskName : $"{ValueTaskName}<{response}>");
            updated = updated.WithReturnType(valueTask.WithTriviaFrom(updated.ReturnType))
                .WithIdentifier(Identifier(pipeline ? "InvokeAsync" : "HandleAsync").WithTriviaFrom(updated.Identifier))
                .WithAdditionalAnnotations(Formatter.Annotation);
            if (pipeline)
            {
                var parameters = updated.ParameterList.Parameters;
                var next = "TNext";
                while (method.ContainingType.TypeParameters.Any(p => p.Name == next))
                    next += "Step";
                updated = updated.AddTypeParameterListParameters(TypeParameter(next))
                    .WithParameterList(updated.ParameterList.WithParameters(parameters.Replace(parameters[1],
                        parameters[1].WithType(IdentifierName(next).WithTriviaFrom(parameters[1].Type!)))));
                if (updated.ExplicitInterfaceSpecifier == null)
                {
                    var continuation = ParseTypeName($"global::Zendiator.IContinuation<{parameters[0].Type}, {response}>");
                    updated = updated.AddConstraintClauses(TypeParameterConstraintClause(IdentifierName(next))
                        .AddConstraints(ClassOrStructConstraint(SyntaxKind.StructConstraint), TypeConstraint(continuation)));
                }
            }
            if (method.IsAsync)
                return updated;
            ExpressionSyntax Wrap(ExpressionSyntax expression) =>
                expression is ThrowExpressionSyntax || expression.HasAnnotation(ValueResult) ? expression :
                ObjectCreationExpression(valueTask).AddArgumentListArguments(Argument(expression.WithoutTrivia())).WithTriviaFrom(expression);
            if (updated.ExpressionBody is { } arrow)
                return updated.WithExpressionBody(arrow.WithExpression(Wrap(arrow.Expression)));
            var returns = updated.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
                .OfType<ReturnStatementSyntax>().Where(r => r.Expression != null);
            return updated.ReplaceNodes(returns, (_, r) => r.WithExpression(Wrap(r.Expression!)));
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            if (node.Name.Identifier.ValueText == "Unit" && IsContract(model.GetSymbolInfo(node, ct).Symbol as INamedTypeSymbol))
                return ParseExpression("global::Zendiator.Unit").WithTriviaFrom(node);
            if (node.Name.Identifier.ValueText == "Task" &&
                model.GetSymbolInfo(node, ct).Symbol is IPropertySymbol { ContainingType.Name: "Unit" } task && IsContract(task.ContainingType))
            {
                var direct = MigratedReturn(node);
                var factory = direct ? ValueTaskName : "global::System.Threading.Tasks.Task";
                var completed = ParseExpression(factory + ".FromResult(global::Zendiator.Unit.Value)").WithTriviaFrom(node);
                return direct ? completed.WithAdditionalAnnotations(ValueResult) : completed;
            }
            if (node.Name.Identifier.ValueText == "CompletedTask" && MigratedReturn(node) &&
                model.GetSymbolInfo(node, ct).Symbol?.ContainingType?.ToDisplayString() == "System.Threading.Tasks.Task")
                return ParseExpression(ValueTaskName + ".CompletedTask").WithTriviaFrom(node).WithAdditionalAnnotations(ValueResult);
            return base.VisitMemberAccessExpression(node);
        }

        private bool MigratedReturn(ExpressionSyntax expression) =>
            expression.Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax &&
            model.GetEnclosingSymbol(expression.SpanStart, ct) is IMethodSymbol { IsAsync: false } enclosing &&
            HandlerContract(enclosing) != null &&
            SymbolEqualityComparer.Default.Equals(enclosing.ReturnType, model.GetTypeInfo(expression, ct).Type);

        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            var result = (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!;
            var target = Dispatch(node, model, ct);
            if (target == "AddZendiator")
                return Register(result);
            if (target != null)
            {
                var renamed = result.Expression switch
                {
                    MemberAccessExpressionSyntax member => (ExpressionSyntax)member.WithName(IdentifierName(target).WithTriviaFrom(member.Name)),
                    MemberBindingExpressionSyntax binding => binding.WithName(IdentifierName(target).WithTriviaFrom(binding.Name)),
                    _ => result.Expression
                };
                result = result.WithExpression(renamed);
                if (target != "HandleAsync")
                {
                    var named = result.ArgumentList.Arguments.Where(a => a.NameColon != null);
                    result = result.ReplaceNodes(named, (_, arg) => arg.WithNameColon(NameColon(
                        arg.NameColon!.Name.Identifier.ValueText == "cancellationToken" ? "token" : "request").WithTriviaFrom(arg.NameColon)));
                }
                if (target == "StreamAsync")
                    return result;
            }
            else if (Continuation(node, result) is { } call)
                result = call;
            else if (node.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FromResult" or "FromException" or "FromCanceled" } &&
                MigratedReturn(node) && model.GetSymbolInfo(node, ct).Symbol?.ContainingType?.ToDisplayString() == "System.Threading.Tasks.Task")
            {
                var factory = (MemberAccessExpressionSyntax)result.Expression;
                return result.WithExpression(factory.WithExpression(ParseExpression(ValueTaskName).WithTriviaFrom(factory.Expression)))
                    .WithAdditionalAnnotations(ValueResult);
            }
            else
                return result;
            if (node.Parent is AwaitExpressionSyntax or ExpressionStatementSyntax or
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait", Parent: InvocationExpressionSyntax { Parent: AwaitExpressionSyntax } })
                return result;
            if (MigratedReturn(node))
                return result.WithAdditionalAnnotations(ValueResult);
            return InvocationExpression(MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                result.WithoutTrivia(), IdentifierName("AsTask"))).WithTriviaFrom(result);
        }

        private InvocationExpressionSyntax? Continuation(InvocationExpressionSyntax node, InvocationExpressionSyntax result)
        {
            var receiver = node.Expression switch
            {
                IdentifierNameSyntax name => name,
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke", Expression: IdentifierNameSyntax name } => name,
                _ => null
            };
            if (receiver == null || model.GetSymbolInfo(receiver, ct).Symbol is not IParameterSymbol
                { Ordinal: 1, ContainingSymbol: IMethodSymbol method } || HandlerContract(method)?.Name != "IPipelineBehavior")
                return null;
            var parameters = node.FirstAncestorOrSelf<MethodDeclarationSyntax>()!.ParameterList.Parameters;
            var token = result.ArgumentList.Arguments.Count == 0 ? IdentifierName(parameters[2].Identifier.WithoutTrivia()) :
                result.ArgumentList.Arguments[0].Expression;
            return InvocationExpression(MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                receiver.WithoutTrivia(), IdentifierName("InvokeAsync")))
                .AddArgumentListArguments(Argument(IdentifierName(parameters[0].Identifier.WithoutTrivia())), Argument(token))
                .WithTriviaFrom(result).WithAdditionalAnnotations(Formatter.Annotation);
        }

        private static InvocationExpressionSyntax Register(InvocationExpressionSyntax node)
        {
            var method = (MemberAccessExpressionSyntax)node.Expression;
            var lambda = (LambdaExpressionSyntax)node.ArgumentList.Arguments[0].Expression;
            var names = lambda.Body.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Select(m => m.Name).OfType<GenericNameSyntax>();
            var configuration = lambda.ReplaceNodes(names, (name, current) => current.WithIdentifier(
                Identifier(name.Identifier.ValueText == "AddBehavior" ? "UseMiddleware" : "ScanHandlers")));
            return InvocationExpression(ParseExpression("global::Zendiator.ZendiatorServiceCollectionExtensions.AddZendiator"))
                .AddArgumentListArguments(Argument(method.Expression.WithoutTrivia()), Argument(configuration))
                .WithTriviaFrom(node).WithAdditionalAnnotations(Formatter.Annotation);
        }
    }
}
