using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace Zendiator.CodeFixes;

internal sealed class HandlerFixAllProvider : FixAllProvider
{
    public override async Task<CodeAction?> GetFixAsync(FixAllContext context)
    {
        var solution = context.Solution;
        var ct = context.CancellationToken;
        var missingRoute = context.CodeFixProvider is GenerateHandlerCodeFixProvider;
        foreach (var project in context.Solution.Projects)
        {
            if (project.Language != LanguageNames.CSharp || context.Scope != FixAllScope.Solution && project.Id != context.Project.Id)
                continue;
            var diagnostics = context.Scope == FixAllScope.Document
                ? await context.GetDocumentDiagnosticsAsync(context.Document!).ConfigureAwait(false)
                : await context.GetAllDiagnosticsAsync(project).ConfigureAwait(false);
            if (diagnostics.IsEmpty)
                continue;
            var current = solution.GetProject(project.Id)!;
            solution = missingRoute
                ? (await GenerateHandlerCodeFixProvider.ApplyAsync(current, diagnostics, ct).ConfigureAwait(false)).Solution
                : await MissingHandlerAttributeCodeFixProvider.ApplyAsync(current, diagnostics, context.Scope == FixAllScope.Document, ct).ConfigureAwait(false);
        }
        return solution == context.Solution ? null : Action(context.Solution, solution,
            missingRoute ? "Register missing handlers" : "Add Handler attributes", context.CodeActionEquivalenceKey);
    }

    internal static CodeAction Action(Solution original, Solution changed, string title, string? key) =>
        CodeAction.Create(title, _ => Task.FromResult(original.Workspace.CurrentSolution == original ? changed : original.Workspace.CurrentSolution), key);
}
