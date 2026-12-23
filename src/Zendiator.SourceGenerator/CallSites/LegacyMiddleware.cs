using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.Tooling;

internal static class LegacyMiddleware
{
    internal static bool HasContracts(TypeDeclarationSyntax type, SemanticModel model, CancellationToken ct) =>
        type.BaseList?.Types.Any(t => Contract(t.Type, model, ct) != null) == true;

    internal static GenericNameSyntax? Contract(TypeSyntax type, SemanticModel model, CancellationToken ct)
    {
        var name = (type as QualifiedNameSyntax)?.Right as GenericNameSyntax ?? type as GenericNameSyntax;
        if (name == null || !IsLegacy(name.Identifier.ValueText, name.Arity))
            return null;
        var symbol = model.GetTypeInfo(type, ct).Type;
        if (symbol is not IErrorTypeSymbol { CandidateSymbols.IsEmpty: true })
            return symbol?.ContainingAssembly?.Name == "Zendiator.Abstractions" &&
                symbol.ContainingNamespace?.ToDisplayString() == "Zendiator" ? name : null;
        if (type is QualifiedNameSyntax qualified)
            return model.GetSymbolInfo(qualified.Left, ct).Symbol is INamespaceSymbol ns && ns.ToDisplayString() == "Zendiator"
                ? name : null;
        return model.LookupNamespacesAndTypes(type.SpanStart, name: "HandlerAttribute").Any(s =>
            s.ContainingAssembly?.Name == "Zendiator.Abstractions" && s.ContainingNamespace?.ToDisplayString() == "Zendiator")
            ? name : null;
    }

    private static bool IsLegacy(string name, int arity) => name switch
    {
        "ISendWrapper" or "IAsyncSendWrapper" or "IPipelineBehavior" or "ISyncPipelineBehavior" => arity is 1 or 2,
        "ISendRequestTransform" or "IAsyncSendRequestTransform" or "IScopedSendBeforeObserver" or "IAsyncStreamBefore"
            or "ISendSuccessObserver" or "IAsyncSendSuccessObserver" or "IScopedSendSuccessObserver"
            or "ISendExceptionObserver" or "IAsyncSendExceptionObserver" or "IScopedSendExceptionObserver"
            or "ISendFinallyObserver" or "IAsyncSendFinallyObserver" or "IScopedSendFinallyObserver" => arity == 1,
        "IStreamItemMap" or "IAsyncStreamItemMap" => arity is 2 or 3,
        "ISendResponseTransform" or "IAsyncSendResponseTransform" or "IScopedSendResponseObserver"
            or "IStreamItemFilter" or "IAsyncStreamItemFilter" => arity == 2,
        _ => false
    };
}
