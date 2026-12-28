using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Zendiator.CodeFixes;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MediatRMigrationAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Migration = new(
        "ZEN2003", "Migrate MediatR to Zendiator", "Migrate MediatR contracts and dispatch to Zendiator",
        "Zendiator", DiagnosticSeverity.Info, true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Migration);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (!start.Compilation.ReferencedAssemblyNames.Any(a => a.Name == "MediatR"))
                return;
            start.RegisterSemanticModelAction(c =>
            {
                var model = c.SemanticModel;
                var token = c.CancellationToken;
                var root = model.SyntaxTree.GetRoot(token);
                foreach (var node in root.DescendantNodes())
                {
                    token.ThrowIfCancellationRequested();
                    var site = node switch
                    {
                        UsingDirectiveSyntax import when IsImport(import, model, token) => import.Name,
                        SimpleNameSyntax name when Target(name.Identifier.ValueText) != null &&
                            IsContract(model.GetSymbolInfo(name, token).Symbol as INamedTypeSymbol) => name,
                        BaseTypeSyntax entry when IsContract(model.GetTypeInfo(entry.Type, token).Type as INamedTypeSymbol) => entry.Type,
                        MethodDeclarationSyntax { Identifier.ValueText: "Handle" } method when
                            HandlerContract(model.GetDeclaredSymbol(method, token) as IMethodSymbol) != null => method.ReturnType,
                        InvocationExpressionSyntax call when Dispatch(call, model, token) != null => call.Expression,
                        _ => null
                    };
                    if (site == null)
                        continue;
                    c.ReportDiagnostic(Diagnostic.Create(Migration, site.GetLocation()));
                    break;
                }
            });
        });
    }

    internal static bool IsImport(UsingDirectiveSyntax import, SemanticModel model, CancellationToken ct) =>
        import.Name != null && model.GetSymbolInfo(import.Name, ct).Symbol is INamespaceSymbol
        { Name: "MediatR", ContainingNamespace.IsGlobalNamespace: true };

    internal static string? Target(string name) => name switch
    {
        "IRequest" or "INotification" or "IStreamRequest" or "IRequestHandler" or "INotificationHandler" or "Unit" => name,
        "IStreamRequestHandler" => "IStreamHandler",
        "IPipelineBehavior" => "IMiddleware",
        "ISender" or "IPublisher" or "IMediator" => "IZendiator",
        _ => null
    };

    internal static bool IsContract(INamedTypeSymbol? type) =>
        type?.ContainingAssembly?.Name is "MediatR" or "MediatR.Contracts" &&
        type.ContainingNamespace.ToDisplayString() == "MediatR" && Target(type.Name) != null;

    internal static INamedTypeSymbol? HandlerContract(IMethodSymbol? method)
    {
        if (method == null || method.Name != "Handle" && method.ExplicitInterfaceImplementations.IsEmpty)
            return null;
        var type = method.ContainingType;
        return type.AllInterfaces.FirstOrDefault(i => i.Name is "IRequestHandler" or "INotificationHandler" or "IPipelineBehavior" &&
            IsContract(i) && i.GetMembers("Handle").Any(m =>
                SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m), method)));
    }

    internal static string? Dispatch(InvocationExpressionSyntax call, SemanticModel model, CancellationToken ct)
    {
        var name = call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            _ => null
        };
        if (name is not ("Send" or "Publish" or "CreateStream" or "Handle" or "AddMediatR") ||
            model.GetSymbolInfo(call, ct).Symbol is not IMethodSymbol method)
            return null;
        if (name == "Handle")
            return (IsContract(method.ContainingType) ? method.ContainingType : HandlerContract(method))?.Name
                is "IRequestHandler" or "INotificationHandler" ? "HandleAsync" : null;
        if (method.ContainingAssembly.Name != "MediatR")
            return null;
        return (method.ContainingType.Name, name) switch
        {
            ("ISender", "Send") => method.Parameters[0].Type.SpecialType == SpecialType.System_Object ? "SendObjectAsync" : "SendAsync",
            ("ISender", "CreateStream") => "StreamAsync",
            ("IPublisher", "Publish") => "PublishAsync",
            ("MediatRServiceCollectionExtensions", "AddMediatR") when CanRegister(call, model, ct) => "AddZendiator",
            _ => null
        };
    }

    private static bool CanRegister(InvocationExpressionSyntax call, SemanticModel model, CancellationToken ct)
    {
        if (call.Expression is not MemberAccessExpressionSyntax || call.ArgumentList.Arguments.Count != 1 ||
            call.ArgumentList.Arguments[0].Expression is not LambdaExpressionSyntax lambda)
            return false;
        bool Supported(ExpressionSyntax expression) =>
            expression is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver },
                ArgumentList.Arguments.Count: 0
            } &&
            model.GetSymbolInfo(receiver, ct).Symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol method } &&
            SymbolEqualityComparer.Default.Equals(method, model.GetSymbolInfo(lambda, ct).Symbol) &&
            model.GetSymbolInfo(expression, ct).Symbol is IMethodSymbol
            {
                ContainingAssembly.Name: "MediatR", ContainingType.Name: "MediatRServiceConfiguration",
                Arity: 1, Name: "RegisterServicesFromAssemblyContaining" or "AddBehavior"
            };
        return lambda.Body is BlockSyntax block
            ? block.Statements.Count > 0 && block.Statements.All(s => s is ExpressionStatementSyntax e && Supported(e.Expression))
            : Supported((ExpressionSyntax)lambda.Body);
    }
}
