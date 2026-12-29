using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.Tooling;

internal static class RouteCall
{
    internal static SimpleNameSyntax? LostSubscription(SemanticModel model, InvocationExpressionSyntax call, CancellationToken ct) =>
        call is { Parent: ExpressionStatementSyntax, Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Subscribe" or "SubscribeAsync" } access } &&
        model.GetSymbolInfo(call, ct).Symbol is IMethodSymbol method &&
        method.ReturnType.ContainingAssembly?.Name == "Zendiator.PubSub" &&
        method.ReturnType.ToDisplayString() == "Zendiator.PubSub.PubSubSubscription" ? access.Name : null;

    internal static (SimpleNameSyntax Name, INamedTypeSymbol Receiver, INamedTypeSymbol Request, INamedTypeSymbol Contract)?
        Missing(SemanticModel model, InvocationExpressionSyntax call, CancellationToken ct)
    {
        var name = call.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            _ => null
        };
        var contractName = name?.Identifier.ValueText switch
        {
            "SendAsync" or "SendAllAsync" => "IRequest",
            "Send" or "SendAll" => "ISyncRequest",
            "StreamAsync" => "IStreamRequest",
            "Publish" or "PublishAsync" => "INotification",
            _ => null
        };
        if (contractName == null || call.ArgumentList.Arguments.Count == 0)
            return null;
        var receiverExpression = call.Expression is MemberAccessExpressionSyntax member
            ? member.Expression : call.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression;
        if (receiverExpression == null || model.GetTypeInfo(receiverExpression, ct).Type is not INamedTypeSymbol
            { Name: "IZendiator" or "Mediator" } receiver ||
            !receiver.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
                a.ConstructorArguments.FirstOrDefault().Value as string == "Zendiator"))
            return null;

        var bound = model.GetSymbolInfo(call, ct).Symbol as IMethodSymbol;
        if (bound != null && (bound.IsExtensionMethod || IsTypedRoute(bound)))
            return null;
        var arg = call.ArgumentList.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText is "request" or "notification" or "input")
            ?? call.ArgumentList.Arguments[0];
        var genericPublish = bound is { Name: "Publish", Arity: 1 };
        var actual = genericPublish ? bound!.TypeArguments[0] : model.GetTypeInfo(arg.Expression, ct).Type;
        if (actual is not INamedTypeSymbol
            { TypeKind: TypeKind.Class or TypeKind.Struct, IsAbstract: false } request)
            return null;
        var contract = request.AllInterfaces.FirstOrDefault(i => i.Name == contractName &&
            i.ContainingAssembly.Name == "Zendiator.Abstractions" && i.ContainingNamespace.ToDisplayString() == "Zendiator");
        if (contract == null)
            return null;
        foreach (var method in receiver.GetMembers(name!.Identifier.ValueText).OfType<IMethodSymbol>())
        {
            if (!IsTypedRoute(method))
                continue;
            var conversion = model.Compilation.ClassifyConversion(request, method.Parameters[0].Type);
            if (genericPublish ? conversion.IsIdentity : conversion.IsImplicit)
                return null;
        }
        return (name, receiver, request, contract);
    }

    private static bool IsTypedRoute(IMethodSymbol method) =>
        !method.IsGenericMethod && method.Parameters.Length != 0 &&
        method.Parameters[0].Type is not { SpecialType: SpecialType.System_Object } and
            not { Name: "IRequest" or "ISyncRequest" or "IStreamRequest", ContainingAssembly.Name: "Zendiator.Abstractions" };
}
