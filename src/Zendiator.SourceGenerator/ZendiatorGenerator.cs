using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Zendiator.Tooling;

namespace Zendiator.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class ZendiatorGenerator : IIncrementalGenerator
{
    private static bool MayMatch(BaseListSyntax bases, bool migration)
    {
        foreach (var item in bases.Types)
        {
            var name = item.Type switch
            {
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                _ => ""
            };
            if (migration ? LegacyMiddleware.MayBeLegacyName(name) :
                name is not ("IEquatable" or "IComparable" or "IDisposable" or "IAsyncDisposable" or "IFormattable" or
                    "ISpanFormattable" or "IUtf8SpanFormattable" or "IParsable" or "ISpanParsable" or "IUtf8SpanParsable" or
                    "IEnumerable" or "IReadOnlyList" or "IReadOnlyCollection" or "ICollection" or "IList"))
                return true;
        }
        return false;
    }

    private static void RegisterDeclarations(IncrementalGeneratorInitializationContext context)
    {
        var inputs = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is StructDeclarationSyntax { AttributeLists.Count: > 0 } or
                RecordDeclarationSyntax { AttributeLists.Count: > 0, ClassOrStructKeyword.ValueText: "struct" } ||
                node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddModule" or "GenerateRequestUnion" } },
            static (ctx, token) => ctx.Node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddModule" } }
                ? new Declaration(Discovery.ModuleInterceptor(ctx, token))
                : InlineUnions.Read(ctx, token)).Where(static entry => entry != default);
        context.RegisterSourceOutput(inputs.Collect(), static (ctx, entries) =>
        {
            string? contracts = null;
            foreach (var entry in entries)
            {
                if (entry.File is { } file)
                    ctx.AddSource(file.Name, file.Body);
                entry.Error?.Report(ctx);
                contracts ??= entry.Contracts;
            }
            if (contracts != null)
                ctx.AddSource("InlineUnion.Contracts.g.cs", contracts);
        });
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        PooledProducerGeneration.Register(context);
        RegisterDeclarations(context);
        var declarations = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is UsingDirectiveSyntax { Name: QualifiedNameSyntax { Right.Identifier.ValueText: "DependencyInjection" } }
                || node is TypeDeclarationSyntax { BaseList: { } bases } && MayMatch(bases, false),
            static (ctx, token) =>
            {
                Issue? migration = null;
                if (ctx.Node is UsingDirectiveSyntax import && LegacyMiddleware.ObsoleteImport(import, ctx.SemanticModel, token))
                    migration = Issue.At("ZEN2002", "Import Zendiator for v2 registration.", import.Name!.GetLocation());
                if (ctx.Node is TypeDeclarationSyntax { BaseList: { } bases } type && MayMatch(bases, true) &&
                    LegacyMiddleware.HasContracts(type, ctx.SemanticModel, token))
                    migration = Issue.At("ZEN2002", $"Migrate '{type.Identifier.ValueText}' to the v2 middleware API.", type.Identifier.GetLocation());
                var notification = ctx.Node is TypeDeclarationSyntax ? Discovery.Notification(ctx, token) : null;
                return (migration, notification);
            });
        var migrations = declarations.Where(static d => d.migration != null).Select(static (d, _) => d.migration!);
        context.RegisterSourceOutput(migrations.Combine(context.CompilationProvider),
            static (ctx, issue) => issue.Left.Report(ctx, issue.Right));
        var events = declarations.Where(static d => d.notification != null).Select(static (d, _) => d.notification!).Collect();
        var handlers = context.SyntaxProvider.ForAttributeWithMetadataName("Zendiator.HandlerAttribute",
            static (node, _) => node is TypeDeclarationSyntax or MethodDeclarationSyntax,
            static (ctx, ct) => new EquatableArray<Handler>(Discovery.Handlers(ctx.TargetSymbol, ctx.SemanticModel.Compilation, ct)))
            .SelectMany(static (group, _) => group.AsEnumerable()).Collect();
        var markers = context.SyntaxProvider.ForAttributeWithMetadataName("Zendiator.ZendiatorCompositionAttribute",
            static (node, _) => node is TypeDeclarationSyntax,
            static (ctx, _) => Discovery.Settings((INamedTypeSymbol)ctx.TargetSymbol)).Collect();
        var middleware = context.SyntaxProvider.ForAttributeWithMetadataName("Zendiator.MiddlewareAttribute",
            static (node, _) => node is TypeDeclarationSyntax,
            static (ctx, _) => Discovery.Middleware((INamedTypeSymbol)ctx.TargetSymbol, null, ctx.SemanticModel.Compilation)).Collect();
        var registrations = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                { Name.Identifier.ValueText: "AddZendiator" or "Create" }
            },
            static (ctx, ct) => Discovery.Read(ctx, ct))
            .Where(static x => x != null).Select(static (x, _) => x!);
        var plan = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.ZendiatorEmitExecutionPlan", out var value) &&
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
        var resolved = registrations.Combine(markers).Combine(middleware)
            .Select(static (item, _) =>
            {
                var ((composition, modules), definitions) = item;
                var settings = modules.FirstOrDefault(m => m.Marker == composition.Marker);
                var stages = new List<Stage>(composition.Stages);
                var issues = new List<Issue>(composition.Issues);
                foreach (var usage in composition.Uses)
                {
                    var stage = usage.Definition ?? definitions.FirstOrDefault(s => s.Service.Type == usage.Type);
                    if (stage == null || stage.Methods.Count == 0)
                        issues.Add(composition.Site with
                        {
                            Message = usage.Type + " has no accessible middleware methods."
                        });
                    else
                        stages.Add(stage with
                        {
                            Predicate = usage.Predicate
                        });
                }
                return composition with
                {
                    Cache = settings?.Cache ?? composition.Cache,
                    Plan = settings?.Plan ?? composition.Plan,
                    Stages = new(stages),
                    Uses = default,
                    Issues = new(issues)
                };
            });
        var input = resolved.Combine(handlers).Combine(events).Combine(plan)
            .Select(static (item, _) =>
            {
                var (((composition, local), notifications), emitPlan) = item;
                var eventsInScope = composition.Scan ? notifications : notifications.Where(n =>
                    composition.Handlers.Any(h => h.Family is Family.Publish or Family.PublishAsync && n.Matches(h.Request.Type)));
                return composition with
                {
                    Plan = composition.Plan || emitPlan,
                    Handlers = composition.Scan ? new(composition.Handlers.Concat(local).Distinct()) : composition.Handlers,
                    Notifications = new(composition.Notifications.Concat(eventsInScope).Distinct())
                };
            }).WithTrackingName("Zendiator.Input");
        PubSubGeneration.Register(context, input);
        var output = input.Collect().SelectMany(static (compositions, _) =>
            compositions.GroupBy(c => c.Namespace).Select(group =>
            {
                var proxy = compositions.Any(c => c.Testing && c.Handlers.Any(h =>
                    h.Service.Dependencies.Contains("global::" + group.Key + ".IZendiator")));
                return new EquatableArray<Composition>(group.Select(c => c with
                {
                    GenerateTestProxy = proxy
                }));
            }))
            .Select(static (group, _) => Fusion.Generate(group.ToArray())).WithTrackingName("Zendiator.Fusion");
        context.RegisterImplementationSourceOutput(output.Select(static (x, _) => x.Plan).Where(static p => p != null).Collect(),
            static (ctx, plans) => ctx.AddSource("Zendiator.Plan.g.cs", plans.IsEmpty ? "" :
                "#if false\nZendiator execution plan\n========================\n\n" + string.Join("\n", plans) + "#endif\n"));
        var adapters = output.SelectMany(static (x, _) => x.Adapters.AsEnumerable()).Collect()
            .Select(static (items, _) => Fusion.EmitAdapters(items.ToArray()));
        context.RegisterSourceOutput(adapters, static (ctx, result) =>
        {
            foreach (var file in result.Files)
                ctx.AddSource(file.Name, file.Body);
            foreach (var issue in result.Issues)
                issue.Report(ctx);
        });
        context.RegisterSourceOutput(output.SelectMany(static (x, _) => x.Files.AsEnumerable()).WithTrackingName("Zendiator.Files"),
            static (ctx, source) => ctx.AddSource(source.Name, source.Body));
        context.RegisterSourceOutput(output.SelectMany(static (x, _) => x.Issues.AsEnumerable()).Combine(context.CompilationProvider),
            static (ctx, issue) => issue.Left.Report(ctx, issue.Right));
    }
}
