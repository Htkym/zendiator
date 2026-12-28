using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Zendiator.SourceGenerator;

internal static partial class Discovery
{
    private static IEnumerable<ExternalMediator> ExternalMediators(INamedTypeSymbol handler)
    {
        var format = Format.WithMemberOptions(SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters)
            .WithGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeTypeConstraints)
            .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName |
                SymbolDisplayParameterOptions.IncludeParamsRefOut);
        foreach (var contract in handler.InstanceConstructors.SelectMany(c => c.Parameters).Select(p => p.Type)
                     .OfType<INamedTypeSymbol>().Where(t => t is { Name: "IZendiator", TypeKind: TypeKind.Interface }))
        {
            var canImport = contract.ContainingNamespace.GetTypeMembers("Mediator").Any(t =>
                t.GetMembers("Register").OfType<IMethodSymbol>().Any(m => m is
                { DeclaredAccessibility: Accessibility.Public, IsStatic: true, Parameters.Length: 2 }));
            var methods = contract.GetMembers().OfType<IMethodSymbol>().ToArray();
            yield return new(Name(contract), new(methods.Select(m => m.ToDisplayString(format) + ";")),
                new(methods.Where(m => !m.Parameters.IsEmpty && m.Parameters[0].Type.IsRefLikeType).Select(m => Name(m.Parameters[0].Type))), canImport);
        }
    }
}

internal sealed partial class Fusion
{
    private void RegisterTestServices(StringBuilder code, Composition call)
    {
        foreach (var service in _services.Where(s => s.Constructible))
        {
            var arguments = string.Join(", ", service.Dependencies.Select(t => $"sp.GetRequiredService<{t.TrimEnd('?')}>()"));
            code.AppendLine($"sp.AddFactory(() => new {service.Type}({arguments}));");
        }
        var proxyIndex = 0;
        foreach (var dependency in _services.SelectMany(s => s.Dependencies).Distinct())
        {
            if (dependency.EndsWith(".IZendiator", StringComparison.Ordinal))
            {
                var ns = dependency.Substring("global::".Length, dependency.Length - "global::.IZendiator".Length);
                var external = call.ExternalMediators.FirstOrDefault(c => c.Type == dependency);
                var proxy = ns + ".TestMediatorProxy";
                if (external != null)
                {
                    var name = "TestMediatorProxy" + proxyIndex++;
                    EmitProxy(ns, string.Join("\n", external.Methods), external, name);
                    proxy = call.Namespace + "." + name;
                }
                code.AppendLine($"global::{proxy}.Attach(sp, spy);");
            }
            if (call.TestPubSub && dependency.StartsWith("global::Zendiator.PubSub.IPublisher<", StringComparison.Ordinal))
            {
                if (SyntaxFactory.ParseTypeName(dependency) is
                    QualifiedNameSyntax { Right: GenericNameSyntax { Arity: 1 } publisher })
                    code.AppendLine($"if (spy != null) sp.Set<{dependency}>(new global::Zendiator.Testing.SpyPublisher<{publisher.TypeArgumentList.Arguments[0]}>(spy, sp.GetService<{dependency}>()));");
            }
        }
    }

    private void EmitProxy(string ns, string signatures, ExternalMediator? external = null, string proxy = "TestMediatorProxy")
    {
        var contract = $"global::{ns}.IZendiator";
        var name = composition.Namespace;
        var code = new StringBuilder(Header);
        code.AppendLine("using global::Zendiator.Testing;");
        code.AppendLine($"namespace {name};");
        code.AppendLine($"internal sealed class {proxy}({contract}? inner, ZendiatorSpy? spy) : {contract} {{");
        code.AppendLine("internal static void Attach(TestServices sp, ZendiatorSpy? spy) {");
        code.AppendLine($"var inner = sp.GetService<{contract}>();");
        if (external == null || external.CanImport)
            code.AppendLine($"inner ??= sp.Create<{contract}>(static services => global::{ns}.Mediator.Register(services, null));");
        code.AppendLine($"sp.Set<{contract}>(new {proxy}(inner, spy)); }}");
        var api = SyntaxFactory.ParseCompilationUnit("interface Api {\n" + signatures + "\n}");
        foreach (var method in api.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var parameters = method.ParameterList.Parameters;
            var message = parameters[0].Identifier.ValueText;
            var token = parameters.First(p => p.Identifier.ValueText == "token").Identifier.ValueText;
            var arguments = string.Join(", ", parameters.Select(p =>
                (p.Modifiers.Any(SyntaxKind.OutKeyword) ? "out " : "") + p.Identifier.Text));
            var result = method.ReturnType.ToString();
            var returns = result == "void" ? "" : "return ";
            var id = method.Identifier.ValueText;
            code.AppendLine("public " + method.WithSemicolonToken(default).ToString().Trim() + " {");
            var type = parameters[0].Type!.ToString();
            if (external?.RefLikeRequests.Contains(type) != true && !_routes.Any(r => r.Request.RefLike && r.Request.Type == type))
            {
                var args = $"{message}, {token}";
                switch (id)
                {
                    case "TrySendAsync":
                        code.AppendLine($"if (spy != null && spy.TryReply({args}, out result)) return true;");
                        break;
                    case "SendAsync" or "SendObjectAsync":
                        var response = method.ReturnType.DescendantNodesAndSelf().OfType<GenericNameSyntax>().FirstOrDefault();
                        var reply = response == null ? "ZendiatorSpy.Ignore(reply)" :
                            $"ZendiatorSpy.Unbox<{response.TypeArgumentList.Arguments[0]}>(reply)";
                        code.AppendLine($"if (spy != null && spy.TryReply({args}, out var reply)) return {reply};");
                        break;
                    case "Send":
                        code.AppendLine($"if (spy != null && spy.TrySend({args}, out var value)) " +
                            (result == "void" ? "return;" : $"return ({result})value!;"));
                        break;
                    case "Publish":
                        code.AppendLine($"if (spy != null && spy.TryPublish({args})) return;");
                        break;
                    case "PublishAsync":
                        code.AppendLine($"if (spy != null && spy.TryPublishAsync({args}, out var published)) return published;");
                        break;
                    case "StreamAsync" or "StreamSource":
                        var generic = method.ReturnType.DescendantNodesAndSelf().OfType<GenericNameSyntax>().First();
                        var item = generic.TypeArgumentList.Arguments.Last();
                        var stream = generic.Arity == 1 ? "items" : $"ZendiatorSpy.AsPooled({message}, items, {token})";
                        code.AppendLine($"if (spy != null && spy.TryStream<{item}>({args}, out var items)) return {stream};");
                        break;
                    default:
                        code.AppendLine($"spy?.Record({message});");
                        break;
                }
            }
            code.AppendLine("if (inner == null) throw ZendiatorRuntime.UnknownRequest();");
            code.AppendLine($"{returns}inner.{id}{method.TypeParameterList}({arguments}); }}");
        }
        code.AppendLine("}");
        _files.Add(new(name.Replace('.', '_') + "." + proxy + ".g.cs", code.ToString()));
    }
}
