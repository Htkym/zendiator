using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Zendiator.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MissingHandlerAttributeCodeFixProvider)), Shared]
public sealed class MissingHandlerAttributeCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create("ZEN0035");

    public override FixAllProvider GetFixAllProvider() => FixAllProvider.Create(async (context, doc, diagnostics) =>
        (await ApplyAsync(doc, diagnostics, true, context.CancellationToken).ConfigureAwait(false))?.GetDocument(doc.Id),
        ImmutableArray.Create(FixAllScope.Document));

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var solution = context.Document.Project.Solution;
        var changed = await ApplyAsync(context.Document, context.Diagnostics, false, context.CancellationToken).ConfigureAwait(false);
        if (changed != null)
            context.RegisterCodeFix(CodeAction.Create("Add Handler attribute", ct =>
                Task.FromResult(solution.Workspace.CurrentSolution == solution ? changed : solution.Workspace.CurrentSolution),
                "Zendiator.AddHandlerAttribute"), context.Diagnostics);
    }

    private static async Task<Solution?> ApplyAsync(Document document, ImmutableArray<Diagnostic> diagnostics, bool sameDocument, CancellationToken ct)
    {
        var solution = document.Project.Solution;
        if (!CanChange(document))
            return null;
        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        if (model == null)
            return null;
        var root = await model.SyntaxTree.GetRootAsync(ct).ConfigureAwait(false);
        var targets = new HashSet<TypeDeclarationSyntax>();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Id != "ZEN0035" || diagnostic.Location.SourceTree != model.SyntaxTree)
                continue;
            var argument = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            if (argument.Parent is not TypeArgumentListSyntax { Arguments.Count: 1, Parent: GenericNameSyntax name } ||
                model.GetSymbolInfo(name, ct).Symbol is not IMethodSymbol
                    { Name: "AddHandler", ContainingAssembly.Name: "Zendiator" } method ||
                method.ContainingType.ToDisplayString() != "Zendiator.ZendiatorConfiguration" ||
                method.TypeArguments[0] is not INamedTypeSymbol handler ||
                !handler.AllInterfaces.Any(i => i.ContainingAssembly.Name == "Zendiator.Abstractions" && i.Name is
                    "IRequestHandler" or "ISyncRequestHandler" or "IStreamHandler" or "IStreamSourceHandler" or
                    "INotificationHandler" or "ISyncNotificationHandler") ||
                UnmarkedDeclaration(handler, model.Compilation, ct) is not { } declaration ||
                sameDocument && declaration.SyntaxTree != model.SyntaxTree)
                continue;
            targets.Add(declaration);
        }
        if (targets.Count == 0)
            return null;
        foreach (var group in targets.GroupBy(t => t.SyntaxTree))
        {
            if (solution.GetDocument(group.Key) is not { } target || !CanChange(target))
                return null;
            var targetRoot = await group.Key.GetRootAsync(ct).ConfigureAwait(false);
            solution = solution.WithDocumentSyntaxRoot(target.Id, targetRoot.ReplaceNodes(group, (original, current) => AddAttribute(original, current)));
        }
        return solution;
    }

    internal static bool CanChange(Document doc) =>
        doc.Project.Solution.Workspace.CanApplyChange(ApplyChangesKind.ChangeDocument) &&
        (doc.FilePath == null || doc.Project.Solution.GetDocumentIdsWithFilePath(doc.FilePath).Length == 1);

    internal static TypeDeclarationSyntax? UnmarkedDeclaration(INamedTypeSymbol handler, Compilation compilation, CancellationToken ct)
    {
        if (handler.IsAbstract || handler.IsFileLocal || !SymbolEqualityComparer.Default.Equals(handler.ContainingAssembly, compilation.Assembly) ||
            !handler.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public) ||
            !compilation.IsSymbolAccessibleWithin(handler, compilation.Assembly) ||
            handler.GetAttributes().Any(a => a.AttributeClass?.Name == "HandlerAttribute"))
            return null;
        var declarations = handler.DeclaringSyntaxReferences.Select(r => r.GetSyntax(ct)).OfType<TypeDeclarationSyntax>()
            .OrderBy(d => d.SpanStart).ToArray();
        if (declarations.Length == 0 || declarations.Any(d => d.SyntaxTree != declarations[0].SyntaxTree))
            return null;
        var model = compilation.GetSemanticModel(declarations[0].SyntaxTree);
        return declarations.Any(d => model.GetDiagnostics(d.Span, ct).Any(e => e.Severity == DiagnosticSeverity.Error))
            ? null : declarations[0];
    }

    internal static TypeDeclarationSyntax AddAttribute(TypeDeclarationSyntax original, TypeDeclarationSyntax current)
    {
        var text = original.SyntaxTree.GetText();
        var line = text.Lines.GetLineFromPosition(original.SpanStart);
        var indent = text.ToString(TextSpan.FromBounds(line.Start, original.SpanStart));
        if (indent.Any(c => c != ' ' && c != '\t'))
            indent = "";
        var eol = text.Lines.Select(l => text.ToString(TextSpan.FromBounds(l.End, l.EndIncludingLineBreak)))
            .FirstOrDefault(s => s.Length != 0) ?? "\n";
        var marker = AttributeList(SingletonSeparatedList(Attribute(ParseName("global::Zendiator.HandlerAttribute"))))
            .WithLeadingTrivia(current.GetLeadingTrivia()).WithTrailingTrivia(EndOfLine(eol), Whitespace(indent));
        var declaration = current.WithoutLeadingTrivia();
        return declaration.WithAttributeLists(declaration.AttributeLists.Insert(0, marker));
    }
}
