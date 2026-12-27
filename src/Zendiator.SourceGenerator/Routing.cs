using System;
using System.Collections.Generic;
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
        foreach (var service in _services.Where(s => s.Constructible && !s.ValueType))
        {
            var arguments = string.Join(", ", service.Dependencies.Select(t => $"sp.GetRequiredService<{t}>()"));
            code.AppendLine($"if (sp.GetService(typeof({service.Type})) is null) sp.Add(new {service.Type}({arguments}));");
        }
        code.AppendLine("return root; }");
    }

    private EquatableArray<Union> RequestUnions()
    {
        if (composition.UnionSelections.Count == 0)
            return composition.Unions;
        var unions = composition.Unions.ToList();
        foreach (var selection in composition.UnionSelections)
        {
            var type = "global::" + composition.Namespace + "." + selection.Name;
            var routes = _routes.Where(r => !r.Publish && r.Request.Matches(selection.Predicate)).ToArray();
            if (unions.Any(u => u.Type == type) || _routes.Any(r => r.Request.Type == type))
            {
                Reject($"Union {type} conflicts with an existing registration.");
                continue;
            }
            if (routes.Length < 2 || routes.Any(r => !r.Request.IsPublic || !r.Request.UnionCase ||
                    r.Method != routes[0].Method) || !UnionDiscovery.EquivalentResults(routes.Select(r => r.Return)))
            {
                Reject($"GenerateRequestUnion for {type} needs at least two public, non-nullable request types with the same dispatch method and result type. Use a route predicate to select compatible cases.");
                continue;
            }
            _files.Add(InlineUnions.Emit(composition.Namespace, selection.Name,
                routes.Select(r => (r.Request.Type, r.Request.Bases.Contains("class"))).ToArray()));
            unions.Add(new(type, new(routes.Select(r => r.Request.Type)), false, false, true, new(routes.Select(_ => true)), routes[0].Family));
        }
        return new(unions);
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
            if (union.SelectedFamily is { } selected && selected != family.Key ||
                union.Notification && family.Key is not (Family.Publish or Family.PublishAsync))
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
            var method = route.Method;
            var result = route.Return;
            var strategy = route.Publish ? ", PublishStrategy? strategy = null" : "";
            var parameter = union.Oblivious ? $"\n#nullable disable annotations\n{union.Type}\n#nullable enable annotations\n" : union.Type;
            var signature = $"{result} {method}({(route.Async ? "" : "in ")}{parameter} request, CancellationToken token = default{strategy})";
            _api.AppendLine(signature + ";");
            const string invalid = "throw global::Zendiator.Dispatch.ZendiatorRequestUnionGuard.InvalidCase();";
            _body.AppendLine($"public {signature} {{");
            _body.AppendLine(union.HasHasValue ? "if (!request.HasValue) " + invalid :
                "global::Zendiator.Dispatch.ZendiatorRequestUnionGuard.ThrowIfEmpty(in request);");
            if (!union.NonBoxing)
                _body.AppendLine("switch (request.Value) {");
            for (var i = 0; i < matches.Length; i++)
            {
                var request = matches[i].Request;
                var type = request.Type;
                var output = request.Bases.Contains("class") ? type + "?" : type;
                var call = $"{method}(v{i}, token{(route.Publish ? ", strategy" : "")})";
                var dispatch = result == "void" ? call + "; return;" : "return " + call + ";";
                _body.AppendLine(union.NonBoxing
                    ? $"if (request.TryGetValue(out {output} v{i})) {{ {dispatch} }}"
                    : $"case {type} v{i}: {dispatch}");
            }
            _body.AppendLine(union.NonBoxing ? invalid + " }" : "default: " + invalid + " } }");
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
        var notifications = _routes.Where(r => r.Family == Family.Publish).ToArray();
        if (notifications.Length != 0)
        {
            const string signature = "void Publish<TNotification>(in TNotification notification, CT token = default, PublishStrategy? strategy = null) where TNotification : global::Zendiator.INotification";
            _api.AppendLine(signature + ";");
            code.AppendLine("public " + signature + " {");
            foreach (var route in notifications)
            {
                var type = route.Request.Type;
                code.AppendLine($"if (typeof(TNotification) == typeof({type})) {{ Publish(in Unsafe.As<TNotification, {type}>(ref Unsafe.AsRef(in notification)), token, strategy); return; }}");
            }
            code.AppendLine("throw new ArgumentException(\"Unknown notification type.\", nameof(notification)); }");
        }
        code.AppendLine("public ValueTask<object?> SendObjectAsync(object request, CancellationToken token = default) => TrySendAsync(request, out var result, token) ? result : throw ZendiatorRuntime.UnknownRequest();");
        const string trySend = "public bool TrySendAsync(object request, out ValueTask<object?> result, CancellationToken token = default) {";
        if (types.Length > 16)
        {
            const string entry = "Func<Mediator, object, CT, ValueTask<object?>>";
            code.AppendLine($"private static readonly global::System.Collections.Frozen.FrozenDictionary<Type, {entry}> Routes =");
            code.AppendLine($"global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(new Dictionary<Type, {entry}> {{");
            foreach (var route in types)
            {
                var type = route.Request.Type;
                var call = $"owner.{route.Method}(({type})value, token)";
                var op = route.Async ? $"Box({call})" : route.Void ? $"{{ {call}; return default; }}" : $"new((object?){call})";
                code.AppendLine($"[typeof({type})] = static (owner, value, token) => {op},");
            }
            code.AppendLine("});");
            code.AppendLine(trySend);
            code.AppendLine("if (request != null && Routes.TryGetValue(request.GetType(), out var send)) { result = send(this, request, token); return true; }");
            code.AppendLine("result = default; return false; }");
        }
        else
        {
            code.AppendLine(trySend + " switch (request) {");
            foreach (var route in types)
            {
                var call = $"{route.Method}(value, token)";
                var operation = route.Async ? $"result = Box({call});" : route.Void ?
                    $"{call}; result = default;" : $"result = new((object?){call});";
                var guard = route.Request.Bases.Contains("sealed") ? "" : $" when request.GetType() == typeof({route.Request.Type})";
                code.AppendLine($"case {route.Request.Type} value{guard}: {operation} return true;");
            }
            code.AppendLine("default: result = default; return false; } }");
        }
        _api.AppendLine("ValueTask<object?> SendObjectAsync(object request, CancellationToken token = default);");
        _api.AppendLine("bool TrySendAsync(object request, out ValueTask<object?> result, CancellationToken token = default);");
        var ns = composition.Namespace;
        var id = ns.Replace('.', '_');
        _files.Add(new(id + ".Dispatch.g.cs", Header + $"namespace {ns} {{ sealed partial class Mediator {{ {code} }} }}"));
    }

    public static Output EmitAdapters(Adapter[] adapters)
    {
        var files = new List<SourceFile>();
        var issues = new List<Issue>();
        foreach (var routes in adapters.Where(a => a.Request.JsonBase != null).GroupBy(a => a.Request.JsonBase!))
        {
            var root = routes.Key;
            var type = root.Type.Substring("global::".Length);
            var index = type.LastIndexOf('.');
            var cases = routes.Select(a => a.Request).GroupBy(m => m.Type).Select(g => g.First()).ToArray();
            var collision = cases.GroupBy(c => c.Name).FirstOrDefault(g => g.Count() > 1);
            if (collision != null)
            {
                issues.Add(routes.First().Site with
                {
                    Message = $"Duplicate JSON discriminator {collision.Key} on {type}."
                });
                continue;
            }
            var json = new StringBuilder("#nullable enable\n");
            if (index >= 0)
                json.AppendLine($"namespace {type.Substring(0, index)};");
            if (root.Declaration != null)
            {
                json.AppendLine("[global::System.Text.Json.Serialization.JsonPolymorphic]");
                foreach (var item in cases)
                    json.AppendLine($"[global::System.Text.Json.Serialization.JsonDerivedType(typeof({item.Type}), \"{item.Name}\")]");
                json.AppendLine($"partial {root.Declaration} {type.Substring(index + 1)} {{ }}");
            }
            json.AppendLine($"internal static class {type.Substring(index + 1)}Json {{");
            json.AppendLine("public static void Configure(global::System.Text.Json.Serialization.Metadata.JsonTypeInfo info) {");
            json.AppendLine($"if (info.Type != typeof({root.Type}) || info.PolymorphismOptions != null) return;");
            json.AppendLine($"if (info is global::System.Text.Json.Serialization.Metadata.JsonTypeInfo<{root.Type}> {{ SerializeHandler: not null }}) throw new global::System.InvalidOperationException(\"Set GenerationMode = JsonSourceGenerationMode.Metadata on the JsonSerializable attribute for {type}.\");");
            json.AppendLine("var options = new global::System.Text.Json.Serialization.Metadata.JsonPolymorphismOptions();");
            foreach (var item in cases)
                json.AppendLine($"options.DerivedTypes.Add(new(typeof({item.Type}), \"{item.Name}\"));");
            json.AppendLine("info.PolymorphismOptions = options; } }");
            files.Add(new(type + ".Json.g.cs", json.ToString()));
        }
        var endpoints = adapters.Where(a => a.Http).ToArray();
        var duplicate = endpoints.GroupBy(r => r.Request.Endpoint, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate != null)
            issues.Add(duplicate.First().Site with
            {
                Message = $"Duplicate HTTP POST endpoint {duplicate.Key}."
            });
        else if (endpoints.Length > 0)
            files.Add(EmitEndpoints(endpoints));
        return new(new(files), new(issues));
    }

    private void Describe(Route route)
    {
        var steps = Services(route).Select(s =>
            s.Type.Replace("global::", "") + (s.Static ? " (static)" : s.Shared ? " (stateless singleton)" :
                s.Lifetime == 2 ? " (transient)" : s.Lifetime == 1 ? " (scoped)" : " (singleton)"));
        var path = string.Join(" → ", steps);
        var name = route.Method + " " + route.Request.Name;
        _plan.Add($"| {name} | {path} |");
        _issues.Add(composition.Site with
        {
            Id = "ZEN2100",
            Message = name + " → " + path
        });
    }

    private string EmitPlan()
    {
        var text = new StringBuilder($"{composition.Namespace}\n--------------------\n\n| Route | Dispatch order |\n| --- | --- |\n");
        foreach (var line in _plan)
            text.AppendLine(line);
        text.AppendLine("\n```mermaid\nflowchart LR");
        foreach (var route in _routes)
        {
            var id = "R" + route.Index;
            text.Append($"{id}[\"{route.Method} {route.Request.Name}\"]");
            var n = 0;
            foreach (var step in Services(route))
                text.Append($" --> {id}S{n++}[\"{step.Type.Replace("global::", "")}\"]");
            text.AppendLine();
        }
        text.AppendLine("```");
        return text.ToString();
    }

    private void Telemetry(Route route, StringBuilder body) =>
        body.AppendLine($"using var measurement = _telemetry.Start(\"Zendiator.{route.Request.Name}\");");

    private static SourceFile EmitEndpoints(Adapter[] routes)
    {
        var code = new StringBuilder(Header);
        code.AppendLine("using global::Microsoft.AspNetCore.Builder;");
        code.AppendLine("using global::Microsoft.AspNetCore.Routing;");
        code.AppendLine("namespace Zendiator; internal static class ZendiatorEndpoints {");
        code.AppendLine("public static IEndpointRouteBuilder MapZendiatorEndpoints(this IEndpointRouteBuilder app) {");
        foreach (var route in routes)
        {
            var path = SymbolDisplay.FormatLiteral(route.Request.Endpoint!, true);
            code.AppendLine($"app.MapPost({path}, async context => {{");
            code.AppendLine($"var mediator = context.RequestServices.GetRequiredService<global::{route.Namespace}.IZendiator>();");
            code.AppendLine($"var request = await ZendiatorHttp.ReadAsync<{route.Request.Type}>(context);");
            code.AppendLine((route.Void ? "" : "var result = ") + "await mediator.SendAsync(request, context.RequestAborted);");
            if (route.Void)
                code.AppendLine("context.Response.StatusCode = 204;");
            else if (route.Cases.Count == 0)
                code.AppendLine("await ZendiatorHttp.WriteAsync(context, result, 200);");
            else
            {
                code.AppendLine("switch (result.Value) {");
                foreach (var type in route.Cases)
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
        return new("Zendiator.Endpoints.g.cs", code.ToString());
    }
}
