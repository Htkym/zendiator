using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Zendiator.SourceGenerator;

internal static partial class Discovery
{
    private static EquatableArray<Endpoint> Endpoints(ITypeSymbol type, INamedTypeSymbol? owner, IMethodSymbol? handler)
    {
        List<Endpoint>? endpoints = null;
        string? metadata = null;
        var attributes = type.GetAttributes();
        if (handler != null)
            attributes = attributes.AddRange(handler.GetAttributes());
        foreach (var attribute in attributes)
        {
            var name = attribute.AttributeClass?.ToDisplayString();
            var method = name switch
            {
                "Zendiator.MapPostAttribute" or "Microsoft.AspNetCore.Mvc.HttpPostAttribute" => "Post",
                "Zendiator.MapGetAttribute" or "Microsoft.AspNetCore.Mvc.HttpGetAttribute" => "Get",
                "Zendiator.MapPutAttribute" or "Microsoft.AspNetCore.Mvc.HttpPutAttribute" => "Put",
                "Zendiator.MapDeleteAttribute" or "Microsoft.AspNetCore.Mvc.HttpDeleteAttribute" => "Delete",
                "Zendiator.MapPatchAttribute" or "Microsoft.AspNetCore.Mvc.HttpPatchAttribute" => "Patch",
                "Zendiator.MapSseAttribute" => "Sse",
                _ => null
            };
            if (method == null || attribute.ConstructorArguments.FirstOrDefault().Value is not string pattern)
                continue;
            var eventType = attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "EventType").Value.Value as string;
            string? arguments = null, error = null;
            if (method is "Get" or "Delete" or "Sse")
                (arguments, error) = BindConstructor((INamedTypeSymbol)type);
            if (eventType?.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                error = "Invalid SSE event type.";
            metadata ??= string.Join(", ", EndpointMetadata(type, owner, handler).Select(AttributeExpression));
            (endpoints ??= new()).Add(new(method, pattern, eventType, arguments, error, metadata,
                name!.StartsWith("Microsoft.AspNetCore.Mvc.", StringComparison.Ordinal)));
        }
        return endpoints == null ? default : new(endpoints);
    }

    private static IEnumerable<AttributeData> EndpointMetadata(ITypeSymbol request, INamedTypeSymbol? owner, IMethodSymbol? handler)
    {
        var attributes = Metadata(request);
        if (owner != null && !SymbolEqualityComparer.Default.Equals(owner, request))
            attributes = attributes.Concat(Metadata(owner));
        if (handler != null)
            attributes = attributes.Concat(Metadata(handler));
        return attributes;

        static IEnumerable<AttributeData> Metadata(ISymbol symbol, bool inherited = false)
        {
            ISymbol? parent = symbol is IMethodSymbol method ? method.OverriddenMethod : (symbol as ITypeSymbol)?.BaseType;
            if (parent != null)
                foreach (var attribute in Metadata(parent, true))
                    yield return attribute;
            foreach (var attribute in symbol.GetAttributes())
            {
                if (attribute.AttributeClass is not { } type)
                    continue;
                if (inherited && type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute"
                    && a.NamedArguments.Any(p => p.Key == "Inherited" && p.Value.Value is false)))
                    continue;
                if (type.AllInterfaces.Any(i => i.ToDisplayString() is
                    "Microsoft.AspNetCore.Authorization.IAuthorizeData" or "Microsoft.AspNetCore.Authorization.IAllowAnonymous" or
                    "Microsoft.AspNetCore.Authorization.IAuthorizationRequirementData" or "Microsoft.AspNetCore.Http.Metadata.ITagsMetadata" or
                    "Microsoft.AspNetCore.Http.Metadata.IEndpointDescriptionMetadata" or "Microsoft.AspNetCore.Http.Metadata.IEndpointSummaryMetadata" or
                    "Microsoft.AspNetCore.Routing.IExcludeFromDescriptionMetadata" or "Microsoft.AspNetCore.Routing.IEndpointGroupNameMetadata" or
                    "Microsoft.AspNetCore.Routing.IEndpointNameMetadata"))
                    yield return attribute;
            }
        }
    }

    private static (string? Arguments, string? Error) BindConstructor(INamedTypeSymbol type)
    {
        var candidates = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public)
            .OrderByDescending(c => c.Parameters.Length).Take(2).ToArray();
        if (candidates.Length == 0 || candidates.Length == 2 && candidates[0].Parameters.Length == candidates[1].Parameters.Length)
            return (null, $"Expected an unambiguous public constructor on {type.Name}.");
        var arguments = new List<string>();
        foreach (var parameter in candidates[0].Parameters)
        {
            var declared = parameter.Type;
            var nullable = declared is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            var element = nullable ? ((INamedTypeSymbol)declared).TypeArguments[0] : declared.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            var name = SymbolDisplay.FormatLiteral(parameter.Name, true);
            var argument = $"ZendiatorHttp.BindParameter<{Name(declared)}>(context, {name}";
            var optional = nullable || parameter.NullableAnnotation == NullableAnnotation.Annotated || parameter.HasExplicitDefaultValue;
            if (element.TypeKind == TypeKind.Enum)
                argument += element.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute")
                    ? $", static value => Enum.Parse<{Name(element)}>(value, true)"
                    : $", static value => Enum.TryParse<{Name(element)}>(value, true, out var item) && Enum.IsDefined(item) ? item : throw new FormatException()";
            else if (element.SpecialType == SpecialType.System_String)
                argument += ", static value => value";
            else if (!element.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.IParsable<TSelf>" &&
                SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], element)))
                return (null, $"Cannot bind {type.Name}.{parameter.Name}. Use a string, enum or IParsable<T>.");
            else if (optional)
                argument += $", static value => Parse<{Name(element)}>(value)";
            if (optional)
            {
                argument += ", true";
                if (parameter.HasExplicitDefaultValue && parameter.ExplicitDefaultValue is { } value)
                    argument += $", ({Name(element)})({SymbolDisplay.FormatPrimitive(value, true, false)})";
            }
            arguments.Add(argument + ")");
        }
        return (string.Join(", ", arguments), null);
    }

    private static HttpResponse Response(ITypeSymbol type)
    {
        if (Implements(type, "Zendiator.IValidationErrors"))
            return new(Name(type), 400, true);
        if (Attribute(type, "HttpStatus")?.ConstructorArguments.FirstOrDefault().Value is int status)
            return new(Name(type), status);
        bool Ends(string suffix) => type.Name.EndsWith(suffix, StringComparison.Ordinal);
        return new(Name(type), Ends("Created") ? 201 : Ends("NoContent") ? 204 :
            Ends("ValidationFailed") ? 400 : Ends("Unauthorized") ? 401 :
            Ends("UnauthorizedError") || Ends("Forbidden") || Ends("ForbiddenError") ? 403 :
            Ends("NotFound") || Ends("NotFoundError") ? 404 : Ends("Conflict") || Ends("ConflictError") ? 409 : 200);
    }
}

internal sealed partial class Fusion
{
    private IEnumerable<Adapter> Adapters()
    {
        foreach (var route in _routes.Where(r => !r.Publish && (r.Request.JsonBase != null && r.Family != Family.Stream ||
                     composition.AspNet && r.Request.Endpoints.Count > 0)))
        {
            var request = composition.AspNet ? route.Request : route.Request with
            {
                Endpoints = default
            };
            var handler = route.Handlers[0];
            var responses = request.Multi && !route.Void ? new(new[] { new HttpResponse(route.Value, 200) }) : handler.Responses;
            yield return new(composition.Namespace, composition.Marker, composition.Site, request,
                route.Method, route.Value, !request.Multi && handler.Cases.Count > 0, responses);
        }
    }

    private static List<(Adapter Route, Endpoint Endpoint)> SelectEndpoints(IEnumerable<Adapter> adapters, List<Issue>? issues)
    {
        var routes = new List<(Adapter Route, Endpoint Endpoint)>();
        foreach (var group in adapters.Where(a => a.Request.Endpoints.Count > 0).GroupBy(a => (a.Namespace, a.Request.Type)))
        {
            var command = group.OrderByDescending(a => a.Method.EndsWith("Async", StringComparison.Ordinal))
                .FirstOrDefault(a => a.Method != "StreamAsync") ?? group.First();
            var stream = group.FirstOrDefault(a => a.Method == "StreamAsync") ?? group.First();
            foreach (var route in group)
            {
                foreach (var endpoint in route.Request.Endpoints)
                {
                    var sse = endpoint.Method == "Sse";
                    if (!endpoint.OnHandler && !ReferenceEquals(route, sse ? stream : command))
                        continue;
                    if (endpoint.Error != null || (route.Method == "StreamAsync") != sse)
                    {
                        issues?.Add(route.Site with
                        {
                            Message = endpoint.Error ?? $"No compatible handler for Map{endpoint.Method} on {group.Key.Type}."
                        });
                        continue;
                    }
                    routes.Add((route, endpoint));
                }
            }
        }
        return routes;
    }

    private static void EmitEndpoints(Adapter[] adapters, List<SourceFile> files, List<Issue> issues)
    {
        var routes = SelectEndpoints(adapters, issues);
        if (routes.Count == 0)
            return;
        var ambiguous = false;
        foreach (var group in routes.GroupBy(r => r.Endpoint.Verb + " " + r.Endpoint.Pattern, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            if (group.Select(r => r.Route.Request.Type).Distinct().Count() > 1 || group.GroupBy(r => r.Route.Namespace).Any(g => g.Count() > 1))
            {
                var (route, endpoint) = group.First();
                issues.Add(route.Site with
                {
                    Message = $"Duplicate HTTP {endpoint.Verb.ToUpperInvariant()} endpoint {endpoint.Pattern}."
                });
            }
            ambiguous = true;
        }
        if (issues.Count != 0)
            return;
        var code = new StringBuilder(Header);
        code.AppendLine("using global::Microsoft.AspNetCore.Builder;");
        code.AppendLine("using global::Microsoft.AspNetCore.Http;");
        code.AppendLine("using global::Microsoft.AspNetCore.Routing;");
        code.AppendLine("namespace Zendiator; internal static class ZendiatorEndpoints {");
        code.AppendLine("private static T Parse<T>(string value) where T : IParsable<T> => T.Parse(value, global::System.Globalization.CultureInfo.InvariantCulture);");
        code.AppendLine("public static IEndpointRouteBuilder MapZendiatorEndpoints(this IEndpointRouteBuilder app) => Map(app, null);");
        code.AppendLine("public static IEndpointRouteBuilder MapZendiatorEndpoints<TComposition>(this IEndpointRouteBuilder app) => Map(app, typeof(TComposition));");
        code.AppendLine("public static RouteGroupBuilder MapZendiatorEndpoints(this RouteGroupBuilder app) { Map(app, null); return app; }");
        code.AppendLine("public static RouteGroupBuilder MapZendiatorEndpoints<TComposition>(this RouteGroupBuilder app) { Map(app, typeof(TComposition)); return app; }");
        code.AppendLine("private static IEndpointRouteBuilder Map(IEndpointRouteBuilder app, Type? composition) {");
        if (ambiguous && routes.All(r => r.Route.Marker != null))
            code.AppendLine("if (composition == null) throw new InvalidOperationException(\"Specify the composition with MapZendiatorEndpoints<TComposition>().\");");
        foreach (var group in routes.GroupBy(r => r.Route.Marker))
        {
            var condition = group.Key == null ? "composition == null" :
                (ambiguous ? "" : "composition == null || ") + $"composition == typeof({group.Key})";
            code.AppendLine($"if ({condition}) {{");
            var metadata = new Dictionary<string, string>();
            string Resolve(string type)
            {
                if (!metadata.TryGetValue(type, out var variable))
                {
                    variable = "json" + metadata.Count;
                    metadata.Add(type, variable);
                    code.AppendLine($"var {variable} = ZendiatorHttp.ResolveMetadata<{type}>(app.ServiceProvider);");
                }
                return variable;
            }
            foreach (var (route, endpoint) in group)
                MapEndpoint(code, route, endpoint, Resolve);
            if (group.Key != null)
                code.AppendLine("if (composition != null) return app;");
            code.AppendLine("}");
        }
        code.AppendLine("if (composition != null) throw new ArgumentException(\"Unknown HTTP composition.\", nameof(composition));");
        code.AppendLine("return app; } }");
        files.Add(new("Zendiator.Endpoints.g.cs", code.ToString()));
    }

    private static void MapEndpoint(StringBuilder code, Adapter route, Endpoint endpoint, Func<string, string> resolve)
    {
        var type = route.Request.Type;
        var request = endpoint.Body ? $"await ZendiatorHttp.ReadAsync(context, {resolve(type)})" : $"new {type}({endpoint.Arguments})";
        var path = SymbolDisplay.FormatLiteral(endpoint.Pattern, true);
        var metadata = new StringBuilder();
        if (endpoint.Metadata.Length > 0)
            metadata.Append($".WithMetadata({endpoint.Metadata})");
        if (endpoint.Body)
            metadata.Append($".Accepts<{type}>(\"application/json\")");
        var body = new StringBuilder();
        var asynchronous = route.Method.EndsWith("Async", StringComparison.Ordinal);
        var awaits = endpoint.Body || asynchronous || route.Result != "void";
        body.AppendLine($"new RouteHandlerBuilder(new[] {{ app.Map{endpoint.Verb}({path}, {(awaits ? "async " : "")}context => {{");
        body.AppendLine($"var request = {request};");
        body.AppendLine($"var mediator = context.RequestServices.GetRequiredService<global::{route.Namespace}.IZendiator>();");
        var call = $"mediator.{route.Method}(request, context.RequestAborted)";
        if (endpoint.Method == "Sse")
        {
            var eventType = endpoint.EventType == null ? "null" : SymbolDisplay.FormatLiteral(endpoint.EventType, true);
            body.AppendLine($"await ZendiatorHttp.WriteSseAsync(context, {call}, {resolve(route.Result)}, {eventType});");
            metadata.Append($".Produces<{route.Result}>(200, \"text/event-stream\")");
        }
        else
        {
            body.AppendLine((route.Result == "void" ? "" : "var result = ") + (asynchronous ? "await " : "") + call + ";");
            if (route.Result == "void")
            {
                metadata.Append(".Produces(204)");
                body.AppendLine("context.Response.StatusCode = 204;");
                if (!awaits)
                    body.AppendLine("return Task.CompletedTask;");
            }
            if (route.Union)
                body.AppendLine("switch (result.Value) {");
            foreach (var response in route.Responses)
            {
                var status = response.Status;
                var json = status >= 400 || status == 204 ? "null" : resolve(response.Type);
                metadata.Append(response.Validation ? $".ProducesValidationProblem({status})" :
                    status >= 400 ? $".ProducesProblem({status})" : status == 204 ? ".Produces(204)" : $".Produces<{response.Type}>({status})");
                if (route.Union)
                    body.Append($"case {response.Type} value: ");
                body.Append($"await ZendiatorHttp.WriteAsync(context, {(route.Union ? "value" : "result")}, {status}, {json});");
                body.AppendLine(route.Union ? " break;" : "");
            }
            if (route.Union)
                body.AppendLine("default: throw new InvalidOperationException(\"Uninitialized response union.\"); }");
        }
        code.Append(body).Append("}) })").Append(metadata).AppendLine(";");
    }
}
