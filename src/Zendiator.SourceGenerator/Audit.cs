using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

internal static partial class Discovery
{
    private static IEnumerable<ServiceRegistration> Registrations(InvocationExpressionSyntax call, IMethodSymbol method, SemanticModel model, CancellationToken token)
    {
        var receiver = method.ReducedFrom != null ? ((MemberAccessExpressionSyntax)call.Expression).Expression :
            call.ArgumentList.Arguments.First().Expression;
        ISymbol? Target(ExpressionSyntax expression)
        {
            while (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax chained })
                expression = chained.Expression;
            return model.GetSymbolInfo(expression, token).Symbol;
        }
        var target = Target(receiver);
        if (target == null)
            yield break;
        var container = (SyntaxNode?)call.FirstAncestorOrSelf<BlockSyntax>() ?? call.SyntaxTree.GetRoot(token);
        foreach (var registration in container.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (registration.Expression is not MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "AddScoped" or "AddTransient" or "AddSingleton" or
                        "TryAddScoped" or "TryAddTransient" or "TryAddSingleton"
                } access || model.GetSymbolInfo(registration, token).Symbol is not IMethodSymbol add ||
                add.ContainingType.ToDisplayString() is not ("Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions" or
                    "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions"))
                continue;
            var arguments = registration.ArgumentList.Arguments;
            var offset = add.ReducedFrom == null ? 1 : 0;
            if (arguments.Count < offset || !SymbolEqualityComparer.Default.Equals(target,
                    Target(offset == 0 ? access.Expression : arguments[0].Expression)))
                continue;
            INamedTypeSymbol? TypeAt(int index) => arguments.Count > index && arguments[index].Expression is TypeOfExpressionSyntax type
                ? model.GetTypeInfo(type.Type, token).Type as INamedTypeSymbol : null;
            var contract = add.Arity == 0 ? TypeAt(offset) : add.TypeArguments[0] as INamedTypeSymbol;
            if (contract == null)
                continue;
            var implementation = add.Arity == 0 ? TypeAt(offset + 1) : add.TypeArguments.Last() as INamedTypeSymbol;
            var service = Activation(implementation ?? contract);
            var constructor = arguments.Skip(offset).All(a => a.Expression is TypeOfExpressionSyntax);
            yield return new(service with
            {
                Site = Issue.At("", "", access.Name.GetLocation()),
                Type = Name(contract),
                ExplicitLifetime = true,
                Lifetime = add.Name switch
                {
                    "AddScoped" or "TryAddScoped" => 1,
                    "AddSingleton" or "TryAddSingleton" => 0,
                    _ => 2
                },
                ThreadSafe = service.ThreadSafe || Has(contract, "ThreadSafeScoped"),
                Dependencies = constructor ? service.Dependencies : default
            }, add.Name.StartsWith("Try", StringComparison.Ordinal));
        }
    }
}

internal sealed partial class Fusion
{
    private void Audit(Composition item)
    {
        bool Parallel(Route route) => route.Family == Family.PublishAsync && route.Handlers.Length > 1 &&
            (route.Request.Strategy == 2 || route.Request.Strategy == null && item.Parallel);
        if (!_services.Any(s => s.Lifetime == 0) && !item.Registrations.Any(r => r.Service.Lifetime == 0) && !_routes.Any(Parallel))
            return;
        var graph = new Dictionary<string, Service>();
        foreach (var (service, tryAdd) in item.Registrations.OrderBy(r => r.Service.Site!.Span.Start))
        {
            if (tryAdd && (graph.ContainsKey(service.Type) ||
                service.Site!.Span.Start > item.Site.Span.Start && _services.Any(s => s.Type == service.Type)))
                continue;
            graph[service.Type] = service;
        }
        foreach (var service in _services)
            if (!graph.ContainsKey(service.Type))
                graph.Add(service.Type, service);
        IEnumerable<Service> Scoped(IEnumerable<string> roots)
        {
            var seen = new HashSet<string>();
            var pending = new Stack<string>(roots);
            while (pending.Count > 0)
            {
                var type = pending.Pop().TrimEnd('?');
                if (!seen.Add(type) || !graph.TryGetValue(type, out var service))
                    continue;
                if (service.Lifetime == 1)
                    yield return service;
                foreach (var dependency in service.Dependencies)
                    pending.Push(dependency);
            }
        }
        foreach (var service in _services.Select(s => graph[s.Type]).Where(s => s.Lifetime == 0 && s.ExplicitLifetime))
            foreach (var captured in Scoped(service.Dependencies))
                _issues.Add((service.Site ?? item.Site) with
                {
                    Id = "ZEN2016",
                    Message = $"Singleton {service.Type} captures scoped {captured.Type}. Use a scoped receiver."
                });
        foreach (var route in _routes.Where(Parallel))
        {
            var shared = new HashSet<string>();
            var reported = new HashSet<string>();
            foreach (var handler in route.Handlers)
            {
                var roots = handler.Stages.Select(s => s.Service.Type).Append(handler.Service.Type).Concat(handler.Arguments)
                    .Concat(handler.Stages.SelectMany(s => s.Methods.SelectMany(m => m.Parameters.Skip(1))));
                foreach (var service in Scoped(roots))
                {
                    var type = service.Type;
                    if (service.ThreadSafe || type is "global::System.IServiceProvider" or "global::System.TimeProvider" ||
                        type.StartsWith("global::Microsoft.Extensions.Logging.ILogger", StringComparison.Ordinal) ||
                        shared.Add(type) || !reported.Add(type))
                        continue;
                    _issues.Add((handler.Service.Site ?? service.Site ?? item.Site) with
                    {
                        Id = "ZEN2015",
                        Message = $"Parallel subscribers for {route.Request.Type} share scoped {type}. Use sequential publication or mark a thread-safe dependency [ThreadSafeScoped]."
                    });
                }
            }
        }
    }
}
