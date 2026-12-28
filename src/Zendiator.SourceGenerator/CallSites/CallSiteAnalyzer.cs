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

    private static readonly DiagnosticDescriptor LostSubscription = new(
        "ZEN2030", "Keep the subscription handle", "Keep the PubSubSubscription and dispose it, or explicitly discard it with '_ ='",
        "Zendiator", DiagnosticSeverity.Warning, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Unregistered, LostSubscription);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterSyntaxNodeAction(c =>
        {
            var call = (InvocationExpressionSyntax)c.Node;
            if (call is { Parent: ExpressionStatementSyntax, Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Subscribe" or "SubscribeAsync" } access } &&
                c.SemanticModel.GetSymbolInfo(call, c.CancellationToken).Symbol is IMethodSymbol method &&
                method.ReturnType.ContainingAssembly?.Name == "Zendiator.PubSub" &&
                method.ReturnType.ToDisplayString() == "Zendiator.PubSub.PubSubSubscription")
                c.ReportDiagnostic(Diagnostic.Create(LostSubscription, access.Name.GetLocation()));
            if (RouteCall.Missing(c.SemanticModel, call, c.CancellationToken) is { } route)
                c.ReportDiagnostic(Diagnostic.Create(Unregistered, route.Name.GetLocation(),
                    route.Receiver, route.Name.Identifier.ValueText, route.Request));
        }, SyntaxKind.InvocationExpression);
    }
}
