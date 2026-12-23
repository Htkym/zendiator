using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Zendiator.Tooling;

namespace Zendiator.SourceGenerator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CallSiteAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Unregistered = new(
        "ZEN2001", "Register the request handler", "'{0}' has no {1} route for '{2}'. Add a handler to this composition.",
        "Zendiator", DiagnosticSeverity.Error, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Unregistered);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterSyntaxNodeAction(c =>
        {
            if (RouteCall.Missing(c.SemanticModel, (InvocationExpressionSyntax)c.Node, c.CancellationToken) is { } route)
                c.ReportDiagnostic(Diagnostic.Create(Unregistered, route.Name.GetLocation(),
                    route.Receiver, route.Name.Identifier.ValueText, route.Request));
        }, SyntaxKind.InvocationExpression);
    }
}
