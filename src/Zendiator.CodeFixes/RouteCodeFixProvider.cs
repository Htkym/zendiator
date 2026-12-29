using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using Zendiator.Tooling;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using static Zendiator.CodeFixes.MissingHandlerAttributeCodeFixProvider;

namespace Zendiator.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RouteCodeFixProvider)), Shared]
public sealed class RouteCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create("ZEN2010", "ZEN2030");
    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var ct = context.CancellationToken;
        if (!CanChange(document) || await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model)
            return;
        var root = await model.SyntaxTree.GetRootAsync(ct).ConfigureAwait(false);
        foreach (var diagnostic in context.Diagnostics)
        {
            if (diagnostic.Location.SourceTree != model.SyntaxTree)
                continue;
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            if (diagnostic.Id == "ZEN2030" && node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is
                { Parent: ExpressionStatementSyntax { Parent: BlockSyntax or GlobalStatementSyntax } statement } call &&
                RouteCall.LostSubscription(model, call, ct)?.Span == diagnostic.Location.SourceSpan)
            {
                var changed = document.WithSyntaxRoot(root.ReplaceNode(statement, UsingDeclaration(root, statement)));
                context.RegisterCodeFix(HandlerFixAllProvider.Action(document.Project.Solution, changed.Project.Solution,
                    "Dispose subscription with using var", "Zendiator.DisposeSubscription"), diagnostic);
            }
            if (diagnostic.Id == "ZEN2010" && diagnostic.Properties.TryGetValue("Response", out var response) && response != null &&
                diagnostic.Properties.TryGetValue("Case", out var missing) && missing != null &&
                await AppendCaseAsync(document.Project, model, node.SpanStart, response, missing, ct).ConfigureAwait(false) is { } updated)
                context.RegisterCodeFix(HandlerFixAllProvider.Action(document.Project.Solution, updated.Project.Solution,
                    $"Add {missing} to {response}", "Zendiator.AddUnionCase"), diagnostic);
        }
    }

    private static LocalDeclarationStatementSyntax UsingDeclaration(SyntaxNode root, ExpressionStatementSyntax statement)
    {
        var used = new HashSet<string>(root.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText));
        var name = "subscription";
        for (int i = 2; used.Contains(name); ++i)
            name = "subscription" + i;
        var variable = VariableDeclarator(name).WithInitializer(EqualsValueClause(statement.Expression.WithoutLeadingTrivia()));
        return LocalDeclarationStatement(VariableDeclaration(IdentifierName("var")).AddVariables(variable))
            .WithUsingKeyword(Token(SyntaxKind.UsingKeyword)).WithSemicolonToken(statement.SemicolonToken)
            .WithLeadingTrivia(statement.GetLeadingTrivia()).WithAdditionalAnnotations(Formatter.Annotation);
    }

    private static async Task<Document?> AppendCaseAsync(Project project, SemanticModel model, int position, string response,
        string missing, CancellationToken ct)
    {
        ITypeSymbol? Resolve(string name)
        {
            var syntax = ParseTypeName(name);
            return syntax.ContainsDiagnostics ? null :
                model.GetSpeculativeTypeInfo(position, syntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
        }

        if (Resolve(response) is not INamedTypeSymbol { IsGenericType: false, DeclaringSyntaxReferences.Length: 1 } union ||
            union.DeclaringSyntaxReferences[0].GetSyntax(ct) is not TypeDeclarationSyntax { Keyword.ValueText: "union" } declaration ||
            project.GetDocument(declaration.SyntaxTree) is not { } target || !CanChange(target) ||
            Resolve(missing) is not { TypeKind: not TypeKind.Error, IsRefLikeType: false } type ||
            !model.Compilation.IsSymbolAccessibleWithin(type, union) ||
            union.InstanceConstructors.Any(c => c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, type)))
            return null;
        var cases = declaration.ChildNodes().FirstOrDefault(n => n.GetFirstToken().IsKind(SyntaxKind.OpenParenToken));
        if (cases == null || cases.ContainsDiagnostics || !cases.GetLastToken().IsKind(SyntaxKind.CloseParenToken))
            return null;
        var last = cases.GetLastToken().GetPreviousToken();
        var text = await target.GetTextAsync(ct).ConfigureAwait(false);
        var separator = last.IsKind(SyntaxKind.CommaToken) ? " " : ", ";
        var name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
            .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
        return target.WithText(text.WithChanges(new TextChange(new TextSpan(last.Span.End, 0), separator + name)));
    }
}
