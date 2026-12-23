using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.Tooling;

internal static class RouteCall
{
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

        var arg = call.ArgumentList.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText is "request" or "notification")
            ?? call.ArgumentList.Arguments[0];
        if (model.GetTypeInfo(arg.Expression, ct).Type is not INamedTypeSymbol
                { TypeKind: TypeKind.Class or TypeKind.Struct, IsAbstract: false } request ||
            model.GetSymbolInfo(call, ct).Symbol is IMethodSymbol { IsExtensionMethod: true })
            return null;
        var contract = request.AllInterfaces.FirstOrDefault(i => i.Name == contractName &&
            i.ContainingAssembly.Name == "Zendiator.Abstractions" && i.ContainingNamespace.ToDisplayString() == "Zendiator");
        if (contract == null)
            return null;
        foreach (var method in receiver.GetMembers(name!.Identifier.ValueText).OfType<IMethodSymbol>())
        {
            if (method.Parameters.Length == 0 || method.IsGenericMethod)
                continue;
            var target = method.Parameters[0].Type;
            if (target.SpecialType != SpecialType.System_Object &&
                model.Compilation.ClassifyConversion(request, target).IsImplicit)
                return null;
        }
        return (name, receiver, request, contract);
    }
}
