using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.Tooling;

internal static class LegacyMiddleware
{
    internal static bool ObsoleteImport(UsingDirectiveSyntax directive, SemanticModel model, CancellationToken ct) =>
        directive.Name is QualifiedNameSyntax { Right.Identifier.ValueText: "DependencyInjection" } old &&
        model.GetSymbolInfo(old.Left, ct).Symbol is INamespaceSymbol ns && ns.ToDisplayString() == "Zendiator" &&
        model.GetSymbolInfo(old, ct).Symbol is not INamespaceSymbol &&
        model.Compilation.GetTypeByMetadataName("Zendiator.ZendiatorConfiguration")?.ContainingAssembly.Name == "Zendiator";

    internal static bool HasContracts(TypeDeclarationSyntax type, SemanticModel model, CancellationToken ct)
    {
        if (type.BaseList == null)
            return false;
        var found = false;
        foreach (var item in type.BaseList.Types)
        {
            if (Contract(item.Type, model, ct) is not { } name)
                continue;
            if (IsStreamWrapper(name))
            {
                var methods = type.Members.OfType<MethodDeclarationSyntax>()
                    .Where(m => m.Identifier.ValueText == "OpenAsync" && Handles(m, name, model, ct)).ToArray();
                if (methods.Length != 1 || !ForwardsUpstream(methods[0], model))
                    return false;
            }
            found = true;
        }
        return found;
    }

    internal static bool Handles(MethodDeclarationSyntax method, GenericNameSyntax contract, SemanticModel model, CancellationToken ct) =>
        method.ParameterList.Parameters.FirstOrDefault()?.Type is { } first &&
        SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(first, ct).Type, model.GetTypeInfo(contract.TypeArgumentList.Arguments[0], ct).Type);

    internal static bool IsStreamWrapper(GenericNameSyntax name) =>
        name.Identifier.ValueText is "IStreamMiddleware" or "IStructStreamMiddleware";

    private static bool ForwardsUpstream(MethodDeclarationSyntax method, SemanticModel model)
    {
        var parameters = method.ParameterList.Parameters;
        var expression = method.ExpressionBody?.Expression ?? (method.Body?.Statements.LastOrDefault() as ReturnStatementSyntax)?.Expression;
        if (parameters.Count != 3 || method.Modifiers.Any(SyntaxKind.AsyncKeyword) ||
            expression is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax call } forward ||
            call.Expression is not IdentifierNameSyntax receiver || call.Name.Identifier.ValueText != "OpenAsync" ||
            receiver.Identifier.ValueText != parameters[1].Identifier.ValueText)
            return false;
        var args = forward.ArgumentList.Arguments;
        if (args.Count != 2 || args[0].Expression is not IdentifierNameSyntax request || args[1].Expression is not IdentifierNameSyntax token ||
            request.Identifier.ValueText != parameters[0].Identifier.ValueText || token.Identifier.ValueText != parameters[2].Identifier.ValueText)
            return false;
        if (method.Body == null || method.Body.Statements.Count == 1)
            return true;
        var statements = method.Body.Statements;
        var nextType = method.TypeParameterList?.Parameters.FirstOrDefault()?.Identifier.ValueText;
        var prior = statements.Take(statements.Count - 1).SelectMany(s => s.DescendantNodesAndSelf());
        if (prior.Any(n => n is ReturnStatementSyntax or UsingStatementSyntax or TryStatementSyntax ||
            n is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } ||
            n is IdentifierNameSyntax id && (id.Identifier.ValueText == receiver.Identifier.ValueText || id.Identifier.ValueText == nextType)))
            return false;
        var flow = model.AnalyzeDataFlow(statements[0], statements[statements.Count - 2]);
        return flow is { Succeeded: true } && !flow.WrittenInside.OfType<IParameterSymbol>().Any();
    }

    internal static bool IsContinuation(GenericNameSyntax name) => name.Arity is 1 or 2 &&
        name.Identifier.ValueText is "IAsyncSendContinuation" or "IRequestContinuation" or "ISendContinuation" or "ISyncRequestContinuation";

    internal static GenericNameSyntax? Contract(TypeSyntax type, SemanticModel model, CancellationToken ct)
    {
        var name = (type as QualifiedNameSyntax)?.Right as GenericNameSyntax ?? type as GenericNameSyntax;
        return name != null && IsLegacy(name.Identifier.ValueText, name.Arity) && IsZendiator(type, model, ct) ? name : null;
    }

    internal static bool IsZendiator(TypeSyntax type, SemanticModel model, CancellationToken ct)
    {
        var symbol = model.GetTypeInfo(type, ct).Type;
        if (symbol is not IErrorTypeSymbol { CandidateSymbols.IsEmpty: true })
            return symbol?.ContainingAssembly?.Name == "Zendiator.Abstractions" &&
                symbol.ContainingNamespace?.ToDisplayString() == "Zendiator";
        if (type is QualifiedNameSyntax qualified)
            return model.GetSymbolInfo(qualified.Left, ct).Symbol is INamespaceSymbol ns && ns.ToDisplayString() == "Zendiator";
        return model.LookupNamespacesAndTypes(type.SpanStart, name: "HandlerAttribute").Any(s =>
            s.ContainingAssembly?.Name == "Zendiator.Abstractions" && s.ContainingNamespace?.ToDisplayString() == "Zendiator");
    }

    internal static bool MayBeLegacyName(string name) => IsLegacy(name, 0);

    private static bool IsLegacy(string name, int arity) => name switch
    {
        "ISendWrapper" or "IAsyncSendWrapper" or "IPipelineBehavior" or "ISyncPipelineBehavior" => arity is 0 or 1 or 2,
        "ISendRequestTransform" or "IAsyncSendRequestTransform" or "IScopedSendBeforeObserver" or "IAsyncStreamBefore"
            or "ISendSuccessObserver" or "IAsyncSendSuccessObserver" or "IScopedSendSuccessObserver"
            or "ISendExceptionObserver" or "IAsyncSendExceptionObserver" or "IScopedSendExceptionObserver"
            or "ISendFinallyObserver" or "IAsyncSendFinallyObserver" or "IScopedSendFinallyObserver" => arity is 0 or 1,
        "IStreamItemMap" or "IAsyncStreamItemMap" => arity is 0 or 2 or 3,
        "ISendResponseTransform" or "IAsyncSendResponseTransform" or "IScopedSendResponseObserver"
            or "IStreamItemFilter" or "IAsyncStreamItemFilter" or "IStreamMiddleware" or "IStructStreamMiddleware" => arity is 0 or 2,
        _ => false
    };
}
