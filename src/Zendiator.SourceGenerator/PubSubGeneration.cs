using System;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

internal static class PubSubGeneration
{
    private sealed record Registration(string Intercept, bool Extension);

    internal static void Register(IncrementalGeneratorInitializationContext context, IncrementalValuesProvider<Composition> input)
    {
        var topics = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is GenericNameSyntax { Identifier.ValueText: "IPublisher" or "ISubscriber" or "ISyncPublisher" or "ISyncSubscriber" },
            static (ctx, token) => Topic(ctx, token)).Where(static topic => topic != null).Collect();
        var registrations = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddZendiatorPubSub" } },
            static (ctx, token) =>
            {
                var call = (InvocationExpressionSyntax)ctx.Node;
                var model = ctx.SemanticModel;
                return model.GetSymbolInfo(call, token).Symbol is IMethodSymbol method &&
                    method.ContainingType.ToDisplayString() == "Zendiator.ZendiatorPubSubServiceCollectionExtensions" &&
                    (method.ReducedFrom ?? method).Parameters.Length == 2 && model.GetInterceptableLocation(call, token) is { } location
                    ? new Registration(location.GetInterceptsLocationAttributeSyntax(), method.ReducedFrom != null) : null;
            }).Where(static r => r != null).Collect();
        var bridge = input.Where(static c => c.PubSub || c.Telemetry).Collect();
        context.RegisterSourceOutput(registrations.Combine(topics).Combine(bridge), static (ctx, data) =>
        {
            var ((calls, found), compositions) = data;
            if (calls.IsEmpty && !compositions.Any(c => c.PubSub))
                return;
            var code = new StringBuilder(Fusion.Header + Fusion.InterceptorAttribute);
            code.AppendLine("namespace Zendiator.Generated.Interceptors { internal static class Topics {");
            for (var i = 0; i < calls.Length; ++i)
            {
                var call = calls[i]!;
                code.AppendLine(call.Intercept);
                code.AppendLine($"internal static IServiceCollection Register{i}({(call.Extension ? "this " : "")}IServiceCollection services, Action<ZendiatorPubSubOptions>? configure) => Add(services, configure);");
            }
            code.AppendLine("internal static IServiceCollection Add(IServiceCollection services, Action<ZendiatorPubSubOptions>? configure) =>");
            code.AppendLine("ZendiatorPubSubServiceCollectionExtensions.AddZendiatorPubSub(services, configure, static options => {");
            if (compositions.Any(c => c.Telemetry))
                code.AppendLine("options.EnableTelemetry = true;");
            var notifications = compositions.Where(c => c.PubSub).SelectMany(c => c.Notifications.Concat(c.Handlers
                .Where(h => h.Family is Family.Publish or Family.PublishAsync).Select(h => h.Request)));
            var defaults = notifications.SelectMany(n => new[] { $"AddTopic<{n.Type}>", $"AddSyncTopic<{n.Type}>" });
            foreach (var topic in found.Concat(defaults).Distinct().OrderBy(t => t, StringComparer.Ordinal))
                code.AppendLine($"options.{topic}();");
            code.AppendLine("}); } }");
            ctx.AddSource("Zendiator.PubSub.g.cs", code.ToString());
        });
    }

    private static string? Topic(GeneratorSyntaxContext context, CancellationToken token)
    {
        var model = context.SemanticModel;
        if (model.Compilation.GetTypeByMetadataName("Zendiator.ZendiatorPubSubOptions") == null ||
            model.GetSymbolInfo(context.Node, token).Symbol is not INamedTypeSymbol { Arity: 1 or 2 } type ||
            type.ContainingAssembly.Name != "Zendiator.PubSub" || type.ContainingNamespace.ToDisplayString() != "Zendiator.PubSub" ||
            type.IsUnboundGenericType || type.TypeArguments.Any(t => !Closed(t) || !model.Compilation.IsSymbolAccessibleWithin(t, model.Compilation.Assembly)))
            return null;
        var sync = type.Name.StartsWith("ISync", StringComparison.Ordinal) ? "Sync" : "";
        var keyed = type.Arity == 2 ? "Keyed" : "";
        return $"Add{sync}{keyed}Topic<{string.Join(", ", type.TypeArguments.Select(Discovery.Name))}>";

        static bool Closed(ITypeSymbol t) => t switch
        {
            IArrayTypeSymbol array => Closed(array.ElementType),
            INamedTypeSymbol named => !named.IsUnboundGenericType && named.TypeArguments.All(Closed) &&
                (named.ContainingType == null || Closed(named.ContainingType)),
            _ => false
        };
    }
}
