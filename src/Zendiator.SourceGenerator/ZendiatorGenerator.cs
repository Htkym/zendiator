using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class ZendiatorGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        PooledProducerGeneration.Register(context);
        var handlers = context.SyntaxProvider.ForAttributeWithMetadataName("Zendiator.HandlerAttribute",
            static (node, _) => node is TypeDeclarationSyntax or MethodDeclarationSyntax,
            static (ctx, ct) => new EquatableArray<Handler>(Discovery.Handlers(ctx.TargetSymbol, ctx.SemanticModel.Compilation, ct)))
            .SelectMany(static (group, _) => group.AsEnumerable()).Collect();
        var events = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is TypeDeclarationSyntax { BaseList: not null },
            static (ctx, ct) => Discovery.Notification(ctx, ct))
            .Where(static n => n != null).Select(static (n, _) => n!).Collect();
        var registrations = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax
                { Name.Identifier.ValueText: "AddZendiator" or "Create" } },
            static (ctx, ct) => Discovery.Read(ctx, ct))
            .Where(static x => x != null).Select(static (x, _) => x!);
        var plan = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.ZendiatorEmitExecutionPlan", out var value) &&
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
        var input = registrations.Combine(handlers).Combine(events).Combine(plan)
            .Select(static (item, _) =>
            {
                var (((composition, local), notifications), emitPlan) = item;
                return composition with
                {
                    Plan = composition.Plan || emitPlan,
                    Handlers = composition.Scan ? new(composition.Handlers.Concat(local).Distinct()) : composition.Handlers,
                    Notifications = composition.Scan ? new(composition.Notifications.Concat(notifications).Distinct()) : composition.Notifications
                };
            }).WithTrackingName("Zendiator.Input");
        var output = input.Collect().SelectMany(static (compositions, _) =>
            compositions.GroupBy(c => c.Namespace).Select(group => Fusion.Generate(group.ToArray())))
            .WithTrackingName("Zendiator.Fusion");
        context.RegisterSourceOutput(output.SelectMany(static (x, _) => x.Files.AsEnumerable()).WithTrackingName("Zendiator.Files"),
            static (ctx, source) => ctx.AddSource(source.Name, source.Body));
        context.RegisterSourceOutput(output.SelectMany(static (x, _) => x.Issues.AsEnumerable()).Combine(context.CompilationProvider),
            static (ctx, issue) => issue.Left.Report(ctx, issue.Right));
    }
}
