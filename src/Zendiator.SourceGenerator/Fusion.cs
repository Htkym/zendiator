using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion(Composition composition)
{
    private const string Generated = "[global::System.CodeDom.Compiler.GeneratedCode(\"Zendiator\", \"2.0.0\")]";
    private const string Header = """
        #nullable enable
        using global::System;
        using global::System.Collections.Generic;
        using global::System.Runtime.CompilerServices;
        using global::System.Threading;
        using global::System.Threading.Tasks;
        using CT = global::System.Threading.CancellationToken;
        using global::Microsoft.Extensions.DependencyInjection;
        using global::Zendiator;
        using static global::Zendiator.ZendiatorRuntime;

        """;

    private readonly StringBuilder _api = new();
    private readonly StringBuilder _body = new();
    private readonly StringBuilder _fields = new();
    private readonly StringBuilder _register = new();
    private readonly List<Issue> _issues = new();
    private readonly List<SourceFile> _files = new();
    private readonly List<Route> _routes = new();
    private readonly List<Service> _services = new();
    private readonly Dictionary<string, string> _receivers = new();
    private readonly List<string> _plan = new();
    private int _configs;
    private bool _requiresScope;

    private sealed record Route(Message Request, Family Family, string Result, Handler[] Handlers, Stage[] Stages, int Index)
    {
        internal bool Async => Family is Family.SendAsync or Family.PublishAsync or Family.Stream;
        internal bool Publish => Family is Family.Publish or Family.PublishAsync;
        internal bool Void => Result == "void";
        internal string Value => Request.Multi && !Void ? Result + "[]" : Result;
        internal string Return => Async ? Void ? "ValueTask" : $"ValueTask<{Value}>" : Value;
        internal string Method => Request.Multi && !Publish ? Async ? "SendAllAsync" : "SendAll" : Family.ToString();
    }

    internal static Output Generate(Composition[] group)
    {
        var fusion = new Fusion(group[0]);
        fusion.Build(group);
        if (fusion._issues.Any(issue => issue.Id != "ZEN2100"))
            fusion._files.Clear();
        return new(new(fusion._files), new(fusion._issues));
    }

    private void Reject(string message, string id = "ZEN2000") =>
        _issues.Add(composition.Site with { Id = id, Message = message });

    private void Build(Composition[] group)
    {
        if (composition.Cache is < 0 or > 2)
            Reject("Invalid ClosedServiceCache setting.");
        foreach (var item in group)
        {
            _issues.AddRange(item.Issues);
            if ((item with { Intercept = composition.Intercept, Site = composition.Site, Extension = composition.Extension }) != composition)
                Reject("Registrations for " + composition.Namespace + " must use the same routes and middleware.");
        }
        var handlers = composition.Handlers;
        foreach (var same in handlers.Where(h => h.Family is Family.Send or Family.SendAsync or Family.Stream)
                     .GroupBy(h => (h.Request.Type, h.Family)))
        {
            var first = same.First();
            if (same.Count() > 1 && !first.Request.Multi)
                Reject("Multiple handlers for " + first.Request.Type + ".");
            else
                Add(first.Request, first.Family, first.Result, same);
        }
        var subscribers = handlers.Where(h => h.Family is Family.Publish or Family.PublishAsync).ToArray();
        foreach (var message in composition.Notifications.Concat(subscribers.Select(h => h.Request))
                     .GroupBy(m => m.Type).Select(g => g.First()))
        {
            var matches = subscribers.Where(h => message.Matches(h.Request.Type)).ToArray();
            if (matches.Length == 0 || matches.Any(h => h.Family == Family.Publish))
                Add(message, Family.Publish, "void", matches.Where(h => h.Family == Family.Publish));
            Add(message, Family.PublishAsync, "void", matches);
        }
        var slots = _services.Where(s => !s.Shared && !s.ValueType && s.Lifetime != 2).ToList();
        var blocks = composition.Cache == 1 || composition.Cache == 2 && slots.Count > 8;
        foreach (var service in _services)
            Register(service, slots.IndexOf(service), blocks);
        foreach (var route in _routes)
        {
            if (route.Family == Family.Stream)
                Stream(route);
            else
                Dispatch(route);
            if (composition.Plan)
                Describe(route);
        }
        foreach (var union in composition.Unions.GroupBy(u => u.Type))
        {
            if (union.Count() != 1 || _routes.Any(r => r.Request.Type == union.Key))
                Reject($"Union {union.Key} conflicts with an existing registration.");
            else
                EmitUnion(union.Single());
        }
        DynamicDispatch();
        if (composition.Plan)
            EmitPlan();
        EmitEndpoints();
        var visibility = _routes.All(r => r.Request.IsPublic) ? "public" : "internal";
        var ns = composition.Namespace;
        var name = ns.Replace('.', '_');
        var shims = new StringBuilder();
        for (var i = 0; i < group.Length; ++i)
        {
            var call = group[i];
            if (call.Testing)
            {
                EmitTest(shims, call);
                continue;
            }
            var generic = call.Marker == null ? "" : "<TComposition>";
            var receiver = call.Extension ? "this " : "";
            shims.AppendLine(call.Intercept);
            shims.AppendLine($"internal static IServiceCollection Register{i}{generic}({receiver}IServiceCollection services, Action<ZendiatorConfiguration>? configure) => global::{ns}.Mediator.Register(services, configure);");
        }
        _files.Add(new(name + ".Composition.g.cs", Header + $$"""
            namespace System.Runtime.CompilerServices
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]
                file sealed class InterceptsLocationAttribute : global::System.Attribute
                {
                    public InterceptsLocationAttribute(int version, string data) { }
                }
            }
            namespace Zendiator.Generated.Interceptors
            {
                file static class Registration
                {
                    {{shims}}
                }
            }
            namespace {{ns}}
            {
                {{Generated}}
                {{visibility}} partial interface IZendiator
                {
                    {{_api}}
                }
                {{Generated}}
                {{visibility}} sealed partial class Mediator : IZendiator
                {
                    private readonly IServiceProvider _sp;
                    private readonly HashSet<Type>? _overrides, _transients;
                    private readonly PublishStrategy _strategy;
                    {{_fields}}
                    {{(composition.Telemetry ? "private global::Microsoft.Extensions.Logging.ILogger? _logger;" : "")}}
                    internal Mediator(IServiceProvider sp, HashSet<Type>? overrides, HashSet<Type>? transients, PublishStrategy strategy)
                    {
                        _sp = sp;
                        {{(composition.Telemetry ? "_logger = sp.GetService<global::Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger(\"Zendiator\");" : "")}}
                        _overrides = overrides;
                        _transients = transients;
                        _strategy = strategy;
                    }
                    [MethodImpl(MethodImplOptions.AggressiveInlining)]
                    private T Get<T>() where T : class, new() =>
                        _overrides != null && _overrides.Contains(typeof(T)) ? _sp.GetRequiredService<T>() : Shared<T>.Instance;
                    [MethodImpl(MethodImplOptions.AggressiveInlining)]
                    private T Get<T>(CT token) where T : class, new()
                    {
                        token.ThrowIfCancellationRequested();
                        return Get<T>();
                    }
                    internal static IServiceCollection Register(IServiceCollection services, Action<ZendiatorConfiguration>? configure)
                    {
                        ArgumentNullException.ThrowIfNull(services);
                        var options = new ZendiatorConfiguration();
                        configure?.Invoke(options);
                        if (global::System.Linq.Enumerable.Any(services, static d => !d.IsKeyedService && d.ServiceType == typeof(IZendiator))) return services;
                        var r = new ZendiatorRuntime.Registration(services);
                        {{_register}}
                        {{(_requiresScope ? "r.RequireScope();" : "")}}
                        return r.Register<IZendiator>(options.Lifetime, (sp, custom, transient) => new Mediator(sp, custom, transient, options.PublishStrategy));
                    }
                    {{_body}}
                }
            }
            """));
    }

    private void Add(Message request, Family family, string result, IEnumerable<Handler> handlers)
    {
        var ordered = handlers.OrderBy(h => h.Order).ThenBy(h => h.Service.Type, StringComparer.Ordinal).ToArray();
        var route = new Route(request, family, result, ordered, Array.Empty<Stage>(), _routes.Count);
        var stages = new List<Stage>();
        foreach (var stage in composition.Stages.Concat(request.Stages).Concat(ordered.SelectMany(h => h.Stages).Distinct()))
        {
            if (!request.Matches(stage.Predicate) || !Applies(route, stage.Constraints))
                continue;
            if (stage.Methods.Count == 0)
            {
                Reject(stage.Service.Type + " has no accessible middleware methods.");
                continue;
            }
            var closed = stage with
            {
                Service = stage.Service with
                {
                    Type = Close(route, stage.Service.Type),
                    Dependencies = new(stage.Service.Dependencies.Select(d => Close(route, d)))
                },
                Methods = new(stage.Methods.Where(m => m.Name is "Invoke" or "InvokeAsync" || Applies(route, m.Constraints))
                    .Where(m => m.Parameters.Count == 0 || Close(route, m.Parameters[0]).Replace("in ", "") == request.Type))
            };
            if (closed.Methods.Count == 0)
                continue;
            if (closed.Config != null)
            {
                var field = "_attribute" + _configs++;
                _fields.AppendLine($"private static readonly {closed.ConfigType} {field} = {closed.Config};");
                closed = closed with { Config = field };
            }
            stages.Add(closed);
        }
        foreach (var service in stages.Select(s => s.Service).Concat(ordered.Select(h => h.Service)))
            if (!service.Static && !_services.Any(s => s.Type == service.Type))
                _services.Add(service);
        _routes.Add(route with { Stages = stages.ToArray() });
    }

    private static string Close(Route route, string type) =>
        type.Replace("$R", route.Request.Type).Replace("$T", route.Void ? "global::Zendiator.Unit" : route.Result);

    private static bool Applies(Route route, EquatableArray<string> constraints) => constraints.All(c =>
    {
        var constraint = Close(route, c.Substring(1));
        return c[0] == 'R' ? route.Request.Matches(constraint) :
            constraint == route.Result || route.Handlers.Any(h => h.ResultTraits.Contains(constraint));
    });

    private void Register(Service service, int index, bool blocks)
    {
        var type = service.Type;
        if (!service.Constructible)
            Reject("No accessible public constructor for " + type + ".");
        var dependencies = string.Join(", ", service.Dependencies.Select(t => $"sp.GetRequiredService<{t}>()"));
        string receiver;
        if (service.ValueType)
        {
            receiver = $"new {type}(" + dependencies.Replace("sp.", "_sp.") + ")";
            _requiresScope |= service.Dependencies.Count != 0;
        }
        else if (service.Shared && service.Dependencies.Count == 0)
        {
            _register.AppendLine($"r.Stateless<{type}>();");
            receiver = $"Get<{type}>()";
        }
        else
        {
            if (service.Shared)
                dependencies = string.Join(", ", service.Dependencies.Select(t => $"Shared<{t}>.Instance"));
            var lifetime = service.ExplicitLifetime || service.Shared ? $"(ServiceLifetime){service.Lifetime ?? 0}" : "options.Lifetime ?? ServiceLifetime.Scoped";
            if (!service.Shared && service.Dependencies.Count == 1)
                _register.AppendLine($"r.Add<{type}, {service.Dependencies[0].TrimEnd('?')}>({lifetime}, static dependency => new {type}(dependency));");
            else
                _register.AppendLine($"r.Add<{type}>({lifetime}, static sp => new {type}({dependencies}));");
            if (index < 0)
                receiver = $"_sp.GetRequiredService<{type}>()";
            else if (blocks)
            {
                if (index % 4 == 0)
                    _fields.AppendLine($"private object?[]? _block{index / 4};");
                receiver = $"GetOrResolve<{type}>(_sp, ref _block{index / 4}, {index % 4}, _transients)";
            }
            else
            {
                _fields.AppendLine($"private {type}? _slot{index};");
                receiver = $"GetOrResolve(_sp, ref _slot{index}, _transients)";
            }
        }
        _receivers.Add(type, receiver);
    }

    private string Receiver(Service service) => service.Static ? service.Type : _receivers[service.Type];

    private string Call(Handler handler, string request, string token, string? receiver = null)
    {
        receiver ??= Receiver(handler.Service);
        if (handler.Contract != null)
            receiver = $"(({handler.Contract}){receiver})";
        var args = new List<string> { request };
        foreach (var argument in handler.Arguments)
            if (argument == "global::System.Threading.CancellationToken")
                args.Add(token);
            else
            {
                _requiresScope = true;
                args.Add($"_sp.GetRequiredService<{argument.TrimEnd('?')}>()");
            }
        return $"{receiver}.@{handler.Method}({string.Join(", ", args)})";
    }
}
