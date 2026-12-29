using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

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
        foreach (var route in _routes.Where(r => !r.Request.Multi && !r.Request.RefLike))
        {
            var type = route.Request.Type;
            if (route.Publish)
                code.AppendLine($"root.Register{route.Method}<{type}>((n, t, s) => mediator.{route.Method}(n, t, s));");
            else if (route.Family == Family.Stream)
                code.AppendLine($"root.RegisterStream<{type}, {route.Result}>((n, t) => mediator.StreamAsync(n, t));");
            else if (!route.Async)
                code.AppendLine($"root.RegisterSend<{type}>((n, t) => " + (route.Void ? "{ mediator.Send(n, t); return null; });" : "mediator.Send(n, t));"));
        }
        RegisterTestServices(code, call);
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
            Declare(signature, matches);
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
            code.AppendLine();
            Declare(signature, notifications, body: code);
            code.AppendLine("public " + signature + " {");
            foreach (var route in notifications)
            {
                var type = route.Request.Type;
                code.AppendLine($"if (typeof(TNotification) == typeof({type})) {{ Publish(in Unsafe.As<TNotification, {type}>(ref Unsafe.AsRef(in notification)), token, strategy); return; }}");
            }
            code.AppendLine("throw new ArgumentException(\"Unknown notification type.\", nameof(notification)); }");
        }
        const string send = "public ValueTask<object?> SendObjectAsync(object request, CancellationToken token = default) => ";
        const string trySend = "public bool TrySendAsync(object request, out ValueTask<object?> result, CancellationToken token = default) {";
        if (types.Length > 16)
        {
            code.AppendLine("""
                private static class ObjectDispatch {
                internal delegate object? Entry(Mediator owner, object value, CT token, ref ValueTask<object?> pending);
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static object? Unwrap<T>(ValueTask<T> operation, ref ValueTask<object?> pending) {
                    if (operation.IsCompletedSuccessfully) return operation.Result;
                    pending = Box(operation);
                    return null;
                }
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                internal static ValueTask<object?> Invoke(Entry route, Mediator owner, object request, CT token) {
                    ValueTask<object?> pending = default;
                    return route(owner, request, token, ref pending) is { } value ? new(value) : pending;
                }
                private static readonly global::System.Collections.Frozen.FrozenDictionary<Type, Entry> Routes;
                private static readonly KeyValuePair<Type, Entry>[] Index = new KeyValuePair<Type, Entry>[256];
                static ObjectDispatch() {
                """);
            code.AppendLine($"var routes = new Dictionary<Type, Entry>({types.Length});");
            foreach (var route in types)
            {
                var type = route.Request.Type;
                var call = $"owner.{route.Method}(({type})value, token)";
                var op = (route.Async, route.Void) switch
                {
                    (true, false) => $"Unwrap({call}, ref pending)",
                    (true, true) => $"{{ pending = Box({call}); return null; }}",
                    (false, true) => $"{{ {call}; return null; }}",
                    _ => $"(object?){call}"
                };
                code.AppendLine($"routes[typeof({type})] = static (owner, value, token, ref pending) => {op};");
            }
            code.AppendLine("Routes = global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(routes, global::System.Collections.Generic.ReferenceEqualityComparer.Instance);");
            code.AppendLine("foreach (var route in Routes) Index[Slot(route.Key)] = route; }");
            code.AppendLine("private static int Slot(Type type) => unchecked((byte)(type.TypeHandle.Value >> 4));");
            code.AppendLine("[MethodImpl(MethodImplOptions.AggressiveInlining)]");
            code.AppendLine("internal static Entry? Find(object request) {");
            code.AppendLine("if (request is null) return null; var type = request.GetType(); ref readonly var hit = ref Index[Slot(type)];");
            code.AppendLine("return hit.Key == type ? hit.Value : Routes.TryGetValue(type, out var route) ? route : null; } }");
            code.AppendLine(send + "ObjectDispatch.Invoke(ObjectDispatch.Find(request) ?? throw ZendiatorRuntime.UnknownRequest(), this, request, token);");
            code.AppendLine(trySend);
            code.AppendLine("if (ObjectDispatch.Find(request) is { } route) { result = ObjectDispatch.Invoke(route, this, request, token); return true; }");
            code.AppendLine("result = default; return false; }");
        }
        else
        {
            code.AppendLine(send + "TrySendAsync(request, out var result, token) ? result : throw ZendiatorRuntime.UnknownRequest();");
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
        EmitEndpoints(adapters, files, issues);
        return new(new(files), new(issues));
    }

    private readonly HashSet<int> _split = new();

    private IEnumerable<string> Optimizations(Route route)
    {
        if (_split.Contains(route.Index))
            yield return "sync-split";
        if (Services(route).Any(s => _fused.ContainsKey(s.Type)))
            yield return "fused-scoped";
        if (route.Family == Family.Stream)
        {
            var handler = route.Handlers[0];
            yield return handler.Cursor != null || handler.Iterator != null ? "pooled-cursor" :
                "iterator-fallback: " + handler.IteratorFallbackReason;
        }
        if (_unions.Any(u => u.NonBoxing && UnionDiscovery.Matches(u.Cases, route.Request.Type)))
            yield return "non-boxing-union";
        if (route.Publish && composition.PubSub)
            yield return "pubsub-bridge";
    }

    private string EmitPlan(IEnumerable<Adapter> adapters)
    {
        var text = new StringBuilder($"{composition.Namespace}\n--------------------\n\n| Route | Dispatch order | Optimization | HTTP | Cascaded |\n| --- | --- | --- | --- | --- |\n");
        var graph = new StringBuilder("\n```mermaid\nflowchart LR\n");
        var endpoints = SelectEndpoints(adapters, null).ToLookup(x => (x.Route.Request.Type, x.Route.Method));
        foreach (var route in _routes)
        {
            var id = "R" + route.Index;
            var name = route.Method + " " + route.Request.Name;
            var steps = Services(route).Select(s =>
                s.Type.Replace("global::", "") + (s.Static ? " (static)" : s.Shared ? " (stateless singleton)" :
                    s.Lifetime == 2 ? " (transient)" : s.Lifetime == 1 ? " (scoped)" : " (singleton)"));
            var path = string.Join(" → ", steps);
            _issues.Add(composition.Site with
            {
                Id = "ZEN2100",
                Message = name + " → " + path
            });
            graph.Append($"{id}[\"{name}\"]");
            var n = 0;
            var last = id;
            foreach (var step in Services(route))
            {
                last = $"{id}S{n++}";
                graph.Append($" --> {last}[\"{step.Type.Replace("global::", "")}\"]");
            }
            graph.AppendLine();
            var http = new List<string>();
            foreach (var (adapter, endpoint) in endpoints[(route.Request.Type, route.Method)])
            {
                var status = endpoint.Method == "Sse" ? "200 (SSE)" : route.Void ? "204" :
                    string.Join(", ", adapter.Responses.Select(r => r.Status).Distinct());
                var pattern = endpoint.Pattern.Replace("\r", "\\r").Replace("\n", "\\n").Replace("|", "&#124;").Replace("\"", "&quot;");
                var label = $"{endpoint.Verb.ToUpperInvariant()} {pattern} → {status}";
                http.Add(label);
                graph.AppendLine($"{id}H{http.Count}[\"{label}\"] --> {id}");
            }
            var follow = new List<string>();
            foreach (var handler in route.Handlers)
            {
                if (handler.Cascade == null)
                    continue;
                foreach (var message in handler.Cascade.Messages)
                {
                    var label = $"{message.Delivery} {message.Message.Type.Replace("global::", "")}";
                    follow.Add(label);
                    graph.AppendLine($"{last} -.-> {id}C{follow.Count}[\"{label}\"]");
                }
            }
            text.AppendLine($"| {name} | {path} | {string.Join(", ", Optimizations(route))} | {string.Join("<br>", http)} | {string.Join("<br>", follow)} |");
        }
        return text.Append(graph).AppendLine("```").ToString();
    }

    private void Telemetry(Route route, StringBuilder body) =>
        body.AppendLine($"using var measurement = _telemetry.Start(\"Zendiator.{route.Request.Name}\");");
}
