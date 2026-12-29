using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.Tooling;

internal static class Registration
{
    internal static SyntaxNode? ModuleBody(INamedTypeSymbol type, Compilation compilation, CancellationToken token)
    {
        if (!type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Zendiator.ZendiatorModuleAttribute") ||
            !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            return null;
        var methods = type.GetMembers("Configure").OfType<IMethodSymbol>().Where(m =>
            m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.ReturnsVoid && m.Arity == 0 &&
            m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
            m.Parameters[0].Type.ToDisplayString() == "Zendiator.ZendiatorConfiguration").ToArray();
        if (methods.Length != 1 ||
            methods[0].DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(token) is not MethodDeclarationSyntax declaration ||
            !compilation.ContainsSyntaxTree(declaration.SyntaxTree))
            return null;
        return (SyntaxNode?)declaration.Body ?? declaration.ExpressionBody?.Expression;
    }
}
