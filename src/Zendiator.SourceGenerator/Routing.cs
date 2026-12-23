using System;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion
{
    private void EmitTest(StringBuilder code, Composition call)
    {
        const string testing = "global::Zendiator.Testing.";
        code.AppendLine(call.Intercept);
        code.AppendLine($"internal static {testing}TestMediator Create<THandler>(object[]? middlewares, {testing}ZendiatorSpy? spy, params object[] services) {{");
        code.AppendLine($"var sp = new {testing}TestServices(middlewares, services);");
        code.AppendLine("var overrides = new HashSet<Type>();");
        foreach (var service in _services)
            code.AppendLine($"overrides.Add(typeof({service.Type}));");
        code.AppendLine($"var mediator = new global::{call.Namespace}.Mediator(sp, overrides, null, default);");
        code.AppendLine($"var root = new {testing}TestMediator(spy, mediator.SendObjectAsync);");
        code.AppendLine("sp.Add(root); if (spy != null) sp.Add(spy);");
        foreach (var service in _services.Where(s => s.Type == call.Marker))
        {
            var arguments = string.Join(", ", service.Dependencies.Select(t => $"sp.GetRequiredService<{t}>()"));
            code.AppendLine($"if (sp.GetService(typeof({service.Type})) is null) sp.Add(new {service.Type}({arguments}));");
        }
        code.AppendLine("return root; }");
    }

    private void EmitUnion(Union union)
    {
        if (union.Cases.Count < 2 || union.Cases.Any(c => c.EndsWith("?", StringComparison.Ordinal)))
        {
            Reject($"Expected a non-nullable C# union for {union.Type}.");
            return;
        }
        var found = false;
        foreach (var family in _routes.GroupBy(r => r.Family))
        {
            if (union.Notification && family.Key is not (Family.Publish or Family.PublishAsync))
                continue;
            var matches = family.Where(r => UnionDiscovery.Matches(union.Cases, r.Request.Type)).ToArray();
            if (matches.Length != union.Cases.Count || !UnionDiscovery.EquivalentResults(matches.Select(r => r.Return)))
                continue;
            if (matches.Any(r => matches.Any(other => r != other && r.Request.Matches(other.Request.Type))))
            {
                Reject("A request union cannot contain overlapping cases.");
                return;
            }
            var route = matches[0];
            var method = family.Key == Family.Stream ? "StreamAsync" : route.Method;
            var result = family.Key == Family.Stream ? $"IAsyncEnumerable<{route.Result}>" : route.Return;
            var strategy = route.Publish ? ", PublishStrategy? strategy = null" : "";
            var parameter = union.Oblivious ? $"\n#nullable disable annotations\n{union.Type}\n#nullable enable annotations\n" : union.Type;
            var signature = $"{result} {method}({(route.Async ? "" : "in ")}{parameter} request, CancellationToken token = default{strategy})";
            _api.AppendLine(signature + ";");
            _body.AppendLine($"public {signature} {{ global::Zendiator.Dispatch.ZendiatorRequestUnionGuard.ThrowIfEmpty(in request); switch (request.Value) {{");
            foreach (var match in matches)
            {
                var call = $"{method}(value, token{(route.Publish ? ", strategy" : "")})";
                _body.AppendLine($"case {match.Request.Type} value: " + (result == "void" ? call + "; return;" : "return " + call + ";"));
            }
            _body.AppendLine("default: throw global::Zendiator.Dispatch.ZendiatorRequestUnionGuard.InvalidCase(); } }");
            found = true;
        }
        if (!found)
            Reject($"Each case in {union.Type} needs the same dispatch family and result type.");
    }

    private void DynamicDispatch()
    {
        var types = _routes.Where(r => !r.Publish && r.Family != Family.Stream && !r.Request.RefLike)
            .GroupBy(r => r.Request.Type).Select(group => group.OrderByDescending(r => r.Async).First())
            .OrderByDescending(r => r.Request.Bases.Count).ToArray();
        var code = new StringBuilder();
        code.AppendLine("public ValueTask<object?> SendObjectAsync(object request, CancellationToken token = default) => TrySendAsync(request, out var result, token) ? result : throw ZendiatorRuntime.UnknownRequest();");
        code.AppendLine("public bool TrySendAsync(object request, out ValueTask<object?> result, CancellationToken token = default) { switch (request) {");
        foreach (var route in types)
        {
            var call = $"{route.Method}(value, token)";
            var operation = route.Async ? $"result = Box({call});" : route.Void ?
                $"{call}; result = default;" : $"result = new((object?){call});";
            var guard = route.Request.Bases.Contains("sealed") ? "" : $" when request.GetType() == typeof({route.Request.Type})";
            code.AppendLine($"case {route.Request.Type} value{guard}: {operation} return true;");
        }
        code.AppendLine("default: result = default; return false; } }");
        _api.AppendLine("ValueTask<object?> SendObjectAsync(object request, CancellationToken token = default);");
        _api.AppendLine("bool TrySendAsync(object request, out ValueTask<object?> result, CancellationToken token = default);");
        var ns = composition.Namespace;
        var id = ns.Replace('.', '_');
        _files.Add(new(id + ".Dispatch.g.cs", Header + $"namespace {ns} {{ sealed partial class Mediator {{ {code} }} }}"));
        if (composition.Testing)
            return;
        foreach (var group in types.Where(r => r.Request.JsonBase != null).GroupBy(r => r.Request.JsonBase))
        {
            var type = group.Key!.Substring("global::".Length);
            var index = type.LastIndexOf('.');
            var json = new StringBuilder("#nullable enable\n");
            if (index >= 0)
                json.AppendLine($"namespace {type.Substring(0, index)};");
            json.AppendLine("[global::System.Text.Json.Serialization.JsonPolymorphic]");
            foreach (var route in group)
                json.AppendLine($"[global::System.Text.Json.Serialization.JsonDerivedType(typeof({route.Request.Type}), \"{route.Request.Name}\")]");
            json.AppendLine($"partial interface {type.Substring(index + 1)} {{ }}");
            json.AppendLine($"internal static class {type.Substring(index + 1)}Json {{");
            json.AppendLine("public static void Configure(global::System.Text.Json.Serialization.Metadata.JsonTypeInfo info) {");
            json.AppendLine($"if (info.Type != typeof({group.Key}) || info.PolymorphismOptions != null) return;");
            json.AppendLine("var options = new global::System.Text.Json.Serialization.Metadata.JsonPolymorphismOptions();");
            foreach (var route in group)
                json.AppendLine($"options.DerivedTypes.Add(new(typeof({route.Request.Type}), \"{route.Request.Name}\"));");
            json.AppendLine("info.PolymorphismOptions = options; } }");
            _files.Add(new(id + "." + type + ".Json.g.cs", json.ToString()));
        }
    }

    private void Describe(Route route)
    {
        var steps = route.Stages.Select(s => s.Service).Concat(route.Handlers.Select(h => h.Service)).Select(s =>
            s.Type.Replace("global::", "") + (s.Static ? " (static)" : s.Shared ? " (stateless singleton)" :
                s.Lifetime == 2 ? " (transient)" : s.Lifetime == 1 ? " (scoped)" : " (singleton)"));
        var path = string.Join(" → ", steps);
        var name = route.Method + " " + route.Request.Name;
        _plan.Add($"| {name} | {path} |");
        _issues.Add(composition.Site with { Id = "ZEN2100", Message = name + " → " + path });
    }

    private void EmitPlan()
    {
        var text = new StringBuilder("Zendiator execution plan\n========================\n\n| Route | Dispatch order |\n| --- | --- |\n");
        foreach (var line in _plan)
            text.AppendLine(line);
        text.AppendLine("\n```mermaid\nflowchart LR");
        foreach (var route in _routes)
        {
            var id = "R" + route.Index;
            text.Append($"{id}[\"{route.Method} {route.Request.Name}\"]");
            var n = 0;
            foreach (var step in route.Stages.Select(s => s.Service).Concat(route.Handlers.Select(h => h.Service)))
                text.Append($" --> {id}S{n++}[\"{step.Type.Replace("global::", "")}\"]");
            text.AppendLine();
        }
        text.AppendLine("```");
        _files.Add(new(composition.Namespace.Replace('.', '_') + ".Plan.g.cs", "#if false\n" + text + "#endif\n"));
    }

    private void Telemetry(Route route, StringBuilder body) =>
        body.AppendLine($"using var measurement = ZendiatorTelemetry.Start(\"Zendiator.{route.Request.Name}\", _logger);");

    private void EmitEndpoints()
    {
        if (composition.Testing)
            return;
        var routes = _routes.Where(r => r.Request.Endpoint != null && r.Family == Family.SendAsync).ToArray();
        if (routes.Length == 0)
            return;
        var code = new StringBuilder(Header);
        code.AppendLine("using global::Microsoft.AspNetCore.Builder;");
        code.AppendLine("using global::Microsoft.AspNetCore.Routing;");
        code.AppendLine($"namespace Zendiator; internal static class Endpoints_{composition.Namespace.Replace('.', '_')} {{");
        code.AppendLine("public static IEndpointRouteBuilder MapZendiatorEndpoints(this IEndpointRouteBuilder app) {");
        foreach (var route in routes)
        {
            var path = SymbolDisplay.FormatLiteral(route.Request.Endpoint!, true);
            code.AppendLine($"app.MapPost({path}, async context => {{");
            code.AppendLine($"var mediator = context.RequestServices.GetRequiredService<global::{composition.Namespace}.IZendiator>();");
            code.AppendLine($"var request = await ZendiatorHttp.ReadAsync<{route.Request.Type}>(context);");
            code.AppendLine((route.Void ? "" : "var result = ") + "await mediator.SendAsync(request, context.RequestAborted);");
            if (route.Void)
                code.AppendLine("context.Response.StatusCode = 204;");
            else if (route.Handlers[0].Cases.Count == 0)
                code.AppendLine("await ZendiatorHttp.WriteAsync(context, result, 200);");
            else
            {
                code.AppendLine("switch (result.Value) {");
                foreach (var type in route.Handlers[0].Cases)
                {
                    var status = type.EndsWith("Created", StringComparison.Ordinal) ? 201 :
                        type.EndsWith("ValidationFailed", StringComparison.Ordinal) ? 400 :
                        type.EndsWith("UnauthorizedError", StringComparison.Ordinal) ? 403 : 200;
                    code.AppendLine($"case {type} value: await ZendiatorHttp.WriteAsync(context, value, {status}); break;");
                }
                code.AppendLine("default: throw new InvalidOperationException(\"Uninitialized response union.\"); }");
            }
            code.AppendLine("});");
        }
        code.AppendLine("return app; } }");
        _files.Add(new(composition.Namespace.Replace('.', '_') + ".Endpoints.g.cs", code.ToString()));
    }
}
