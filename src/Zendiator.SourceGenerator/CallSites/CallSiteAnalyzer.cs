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

    private static readonly DiagnosticDescriptor Legacy = new(
        "ZEN2002", "Convert v1 middleware", "Migrate '{0}' to the Zendiator v2 API",
        "Zendiator", DiagnosticSeverity.Warning, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Unregistered, Legacy);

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
        context.RegisterSyntaxNodeAction(c =>
        {
            var import = (UsingDirectiveSyntax)c.Node;
            if (LegacyMiddleware.ObsoleteImport(import, c.SemanticModel, c.CancellationToken))
                c.ReportDiagnostic(Diagnostic.Create(Legacy, import.Name!.GetLocation(), import.Name));
        }, SyntaxKind.UsingDirective);
        context.RegisterSyntaxNodeAction(c =>
        {
            var declaration = (TypeDeclarationSyntax)c.Node;
            if (declaration.BaseList != null && LegacyMiddleware.HasContracts(declaration, c.SemanticModel, c.CancellationToken))
                c.ReportDiagnostic(Diagnostic.Create(Legacy, declaration.Identifier.GetLocation(), declaration.Identifier.ValueText));
        }, SyntaxKind.ClassDeclaration, SyntaxKind.StructDeclaration, SyntaxKind.RecordDeclaration, SyntaxKind.RecordStructDeclaration);
    }
}
