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
using Zendiator.Tooling;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Zendiator.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MiddlewareCodeFixProvider)), Shared]
public sealed class MiddlewareCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create("ZEN2002");

    public override FixAllProvider GetFixAllProvider() =>
        FixAllProvider.Create((context, document, diagnostics) => RewriteAsync(document, diagnostics, context.CancellationToken));

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var doc = context.Document;
        var updated = await RewriteAsync(doc, context.Diagnostics, context.CancellationToken).ConfigureAwait(false);
        if (updated == null)
            return;
        context.RegisterCodeFix(CodeAction.Create("Convert to Zendiator middleware", ct =>
        {
            var solution = doc.Project.Solution.Workspace.CurrentSolution;
            return Task.FromResult(solution == doc.Project.Solution ? updated.Project.Solution : solution);
        }, "Zendiator.ConvertMiddleware"), context.Diagnostics);
    }

    private static async Task<Document?> RewriteAsync(Document document, ImmutableArray<Diagnostic> diagnostics, CancellationToken ct)
    {
        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (model == null || root == null || !MissingHandlerAttributeCodeFixProvider.CanChange(document))
            return null;
        var types = diagnostics.Where(d => d.Id == "ZEN2002" && d.Location.SourceTree == model.SyntaxTree)
            .Select(d => root.FindToken(d.Location.SourceSpan.Start).Parent)
            .OfType<TypeDeclarationSyntax>()
            .Where(type => LegacyMiddleware.HasContracts(type, model, ct))
            .Distinct().ToArray();
        if (types.Length == 0)
            return null;
        return document.WithSyntaxRoot(root.ReplaceNodes(types, (original, current) => Convert(original, current, model, ct)));
    }

    private static TypeDeclarationSyntax Convert(TypeDeclarationSyntax original, TypeDeclarationSyntax current, SemanticModel model, CancellationToken ct)
    {
        var bases = current.BaseList!.Types;
        var members = current.Members;
        for (int i = bases.Count - 1; i >= 0; i--)
        {
            var contract = LegacyMiddleware.Contract(original.BaseList!.Types[i].Type, model, ct);
            if (contract == null)
                continue;
            var legacy = contract.Identifier.ValueText;
            bool? asynchronous = legacy switch
            {
                "IAsyncSendWrapper" or "IPipelineBehavior" => true,
                "ISendWrapper" or "ISyncPipelineBehavior" => false,
                _ => null
            };
            var arguments = contract.TypeArgumentList;
            if (asynchronous is bool asyncWrapper)
            {
                if (contract.Arity == 1)
                    arguments = arguments.AddArguments(ParseTypeName("global::Zendiator.Unit"));
                var wrapper = NewContract(asyncWrapper ? "IMiddleware" : "ISyncMiddleware", arguments);
                var old = bases[i];
                bases = bases.Replace(old, old.WithType(wrapper.WithTriviaFrom(old.Type)));
            }
            else
            {
                bases = bases.RemoveAt(i);
            }

            for (int j = 0; j < members.Count; j++)
            {
                if (original.Members[j] is not MethodDeclarationSyntax method || method.ParameterList.Parameters.Count == 0 ||
                    method.ParameterList.Parameters[0].Type is not { } first ||
                    !SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(first, ct).Type,
                        model.GetTypeInfo(contract.TypeArgumentList.Arguments[0], ct).Type))
                    continue;
                var implementation = method.ExplicitInterfaceSpecifier;
                if (implementation != null && LegacyMiddleware.Contract(implementation.Name, model, ct)?.Identifier.ValueText != legacy)
                    continue;
                var updated = (MethodDeclarationSyntax)members[j];
                if (implementation != null)
                    updated = updated.WithExplicitInterfaceSpecifier(null).WithModifiers(updated.Modifiers.Insert(0, Token(SyntaxKind.PublicKeyword)));
                if (asynchronous is bool isAsync && method.TypeParameterList?.Parameters.Count == 1 &&
                    method.ParameterList.Parameters.Count == 3 && method.Identifier.ValueText == legacy switch
                    {
                        "IAsyncSendWrapper" => "InvokeAsync",
                        "ISendWrapper" => "Invoke",
                        "IPipelineBehavior" => "HandleAsync",
                        _ => "Handle"
                    })
                {
                    var next = method.TypeParameterList.Parameters[0].Identifier;
                    var continuation = NewContract(isAsync ? "IContinuation" : "ISyncContinuation", arguments);
                    var constraint = TypeParameterConstraintClause(IdentifierName(next))
                        .AddConstraints(ClassOrStructConstraint(SyntaxKind.StructConstraint), TypeConstraint(continuation));
                    updated = Rename(updated.WithConstraintClauses(SingletonList(constraint)), isAsync ? "InvokeAsync" : "Invoke");
                    if (contract.Arity == 1)
                        updated = ReturnUnit(method, updated, isAsync, model);
                }
                else if (legacy is "ISendExceptionObserver" or "IScopedSendExceptionObserver" or "IAsyncSendExceptionObserver"
                    && method.ParameterList.Parameters.Count == 3 && method.Identifier.ValueText is "OnException" or "OnExceptionAsync"
                    && model.GetTypeInfo(method.ParameterList.Parameters[1].Type!, ct).Type?.ToDisplayString() == "System.Exception")
                {
                    updated = Rename(updated, method.Identifier.ValueText == "OnException" ? "OnError" : "OnErrorAsync");
                }
                if (updated != members[j])
                    members = members.Replace(members[j], updated);
            }
        }

        var result = current.WithMembers(members).WithBaseList(bases.Count == 0 ? null : current.BaseList.WithTypes(bases));
        if (model.GetDeclaredSymbol(original, ct)?.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Zendiator.MiddlewareAttribute") != true)
        {
            var marker = AttributeList(SingletonSeparatedList(Attribute(ParseName("global::Zendiator.MiddlewareAttribute"))));
            result = result.WithoutLeadingTrivia().AddAttributeLists(marker).WithLeadingTrivia(result.GetLeadingTrivia());
        }
        return result.WithAdditionalAnnotations(Formatter.Annotation);
    }

    private static MethodDeclarationSyntax Rename(MethodDeclarationSyntax method, string name) =>
        method.WithIdentifier(Identifier(name).WithTriviaFrom(method.Identifier));

    private static NameSyntax NewContract(string name, TypeArgumentListSyntax arguments) =>
        QualifiedName(ParseName("global::Zendiator"), GenericName(Identifier(name), arguments.WithoutTrivia()));

    private static MethodDeclarationSyntax ReturnUnit(MethodDeclarationSyntax original, MethodDeclarationSyntax method,
        bool isAsync, SemanticModel model)
    {
        var result = method.WithReturnType(ParseTypeName(isAsync
            ? "global::System.Threading.Tasks.ValueTask<global::Zendiator.Unit>" : "global::Zendiator.Unit").WithTriviaFrom(method.ReturnType));
        var hasAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
        if (isAsync && !hasAsync)
        {
            ExpressionSyntax ConvertReturn(ExpressionSyntax value)
            {
                if (value is ConditionalExpressionSyntax choice)
                    return choice.WithWhenTrue(ConvertReturn(choice.WhenTrue)).WithWhenFalse(ConvertReturn(choice.WhenFalse));
                if (value is ThrowExpressionSyntax || value.IsKind(SyntaxKind.DefaultLiteralExpression) ||
                    value is InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax
                        { Expression: IdentifierNameSyntax receiver, Name.Identifier.ValueText: "InvokeAsync" }
                    } &&
                    receiver.Identifier.ValueText == method.ParameterList.Parameters[1].Identifier.ValueText)
                    return value;
                return InvocationExpression(ParseExpression("global::Zendiator.ZendiatorRuntime.AsUnit"))
                    .AddArgumentListArguments(Argument(value));
            }
            if (result.ExpressionBody is { } arrow)
                return result.WithExpressionBody(arrow.WithExpression(ConvertReturn(arrow.Expression)));
            var pending = result.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
                .OfType<ReturnStatementSyntax>().Where(r => r.Expression != null);
            return result.ReplaceNodes(pending, (_, r) => r.WithExpression(ConvertReturn(r.Expression!)));
        }
        if (method.ExpressionBody is { Expression: { } expression })
        {
            if (expression is ThrowExpressionSyntax)
                return result;
            return result.WithExpressionBody(null).WithSemicolonToken(default)
                .WithBody(Block(ExpressionStatement(expression), ReturnStatement(LiteralExpression(SyntaxKind.DefaultLiteralExpression))));
        }
        if (original.Body == null || method.Body == null)
            return result;
        var returns = method.Body.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
            .OfType<ReturnStatementSyntax>().Where(r => r.Expression == null);
        var body = method.Body.ReplaceNodes(returns, (_, r) => r.WithExpression(LiteralExpression(SyntaxKind.DefaultLiteralExpression)));
        if (model.AnalyzeControlFlow(original.Body)?.EndPointIsReachable == true)
            body = body.AddStatements(ReturnStatement(LiteralExpression(SyntaxKind.DefaultLiteralExpression)));
        return result.WithBody(body);
    }
}
