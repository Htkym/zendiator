using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion(Composition composition)
{
    private static readonly string Generated = $"[global::System.CodeDom.Compiler.GeneratedCode(\"Zendiator\", \"{typeof(Fusion).Assembly.GetName().Version.ToString(3)}\")]";
    internal const string InterceptorAttribute = """
            namespace System.Runtime.CompilerServices
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]
                file sealed class InterceptsLocationAttribute : global::System.Attribute
                {
                    public InterceptsLocationAttribute(int version, string data) { }
                }
            }
            """;
    internal const string Header = """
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

    private const string SharedAccessors = """
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private T Get<T>() where T : notnull, new() =>
            _overrides != null && _overrides.Contains(typeof(T)) ? _sp.GetRequiredService<T>() : Shared<T>.Instance;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private T Get<T>(CT token) where T : class, new()
        {
            token.ThrowIfCancellationRequested();
            return Get<T>();
        }
        """;

    private readonly StringBuilder _api = new();
    private readonly StringBuilder _body = new();
    private readonly StringBuilder _fields = new();
    private readonly StringBuilder _register = new();
    private readonly List<Issue> _issues = new();
    private readonly List<SourceFile> _files = new();
    private readonly List<Route> _routes = new();
    private EquatableArray<Union> _unions;
    private readonly List<Service> _services = new();
    private readonly Dictionary<string, int> _slots = new();
    private readonly Dictionary<string, int> _fused = new();
    private bool _groupFused;
    private readonly HashSet<string> _container = new();
    private bool _blocks;
    private int _configs;
    private bool _requiresScope;

    private sealed record Route(Message Request, Family Family, string Result, Handler[] Handlers, Stage[] Stages, int Index)
    {
        internal bool Async => Family is Family.SendAsync or Family.PublishAsync or Family.Stream;
        internal Cascade? Cascade => Handlers.Length == 1 ? Handlers[0].Cascade : null;
        internal bool Publish => Family is Family.Publish or Family.PublishAsync;
        internal bool Void => Result == "void";
        internal string Value => Request.Multi && !Void ? Result + "[]" : Result;
        internal string Return => Family == Family.Stream ? $"IAsyncEnumerable<{Result}>" :
            Async ? Void ? "ValueTask" : $"ValueTask<{Value}>" : Value;
        internal string Method => Family == Family.Stream ? "StreamAsync" :
            Request.Multi && !Publish ? Async ? "SendAllAsync" : "SendAll" : Family.ToString();
    }

    internal static IEnumerable<Message> Published(Composition composition) => composition.Notifications
        .Concat(composition.Handlers.Where(h => h.Cascade != null).SelectMany(h => h.Cascade!.Messages)
            .Where(m => m.Delivery == Delivery.Notification).Select(m => m.Message))
        .Concat(composition.Handlers.Where(h => h.Family is Family.Publish or Family.PublishAsync).Select(h => h.Request));

    internal static Output Generate(Composition[] group)
    {
        var fusion = new Fusion(group[0]);
        fusion.Build(group);
        if (fusion._issues.Any(issue => issue.Id is not ("ZEN2100" or "ZEN2015")))
            fusion._files.Clear();
        if (fusion._files.Count == 0 || group[0].Testing)
            return new(new(fusion._files), new(fusion._issues));
        var adapters = new EquatableArray<Adapter>(fusion.Adapters());
        var plan = group[0].Plan ? fusion.EmitPlan(adapters) : null;
        return new(new(fusion._files), new(fusion._issues), adapters, plan);
    }

    private void Reject(string message, string id = "ZEN2000") =>
        _issues.Add(composition.Site with
        {
            Id = id,
            Message = message
        });

    private void Build(Composition[] group)
    {
        if (composition.Cache is < 0 or > 2)
            Reject("Invalid ClosedServiceCache setting.");
        foreach (var item in group)
        {
            _issues.AddRange(item.Issues);
            if ((item with
            {
                Intercept = composition.Intercept,
                Site = composition.Site,
                Extension = composition.Extension,
                Registrations = composition.Registrations,
                Parallel = composition.Parallel
            }) != composition)
                Reject("Registrations for " + composition.Namespace + " must use the same routes and middleware.");
        }
        var handlers = composition.Handlers;
        foreach (var same in handlers.Where(h => h.Family is Family.Send or Family.SendAsync or Family.Stream)
                     .GroupBy(h => (h.Request.Type, h.Family)))
        {
            var first = same.First();
            if (same.Count() > 1 && !first.Request.Multi)
                Reject("Multiple handlers for " + first.Request.Type + ".");
            else if (composition.AspNet && first.Request.Multi && same.Skip(1).Any(h => !h.Request.Endpoints.Equals(first.Request.Endpoints)))
                Reject($"All handlers for {first.Request.Type} must share HTTP metadata and routes. Declare them on the request.");
            else
                Add(first.Request, first.Family, first.Result, same);
        }
        var subscribers = handlers.Where(h => h.Family is Family.Publish or Family.PublishAsync).ToArray();
        foreach (var message in Published(composition)
                     .GroupBy(m => m.Type).Select(g => g.First()))
        {
            var matches = subscribers.Where(h => message.Matches(h.Request.Type)).ToArray();
            if (matches.Length == 0 || matches.Any(h => h.Family == Family.Publish))
                Add(message, Family.Publish, "void", matches.Where(h => h.Family == Family.Publish));
            Add(message, Family.PublishAsync, "void", matches);
        }
        _unions = RequestUnions();
        ValidateCascades();
        if (composition.PubSub)
        {
            _requiresScope = true;
            _register.AppendLine("global::Zendiator.Generated.Interceptors.Topics.Add(services, null);");
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in _routes.SelectMany(Services))
            if (!service.Static && seen.Add(service.Type))
                _services.Add(service);
        foreach (var item in group)
            Audit(item);
        foreach (var service in _services)
            if (!service.Shared && !service.ValueType && service.Lifetime != 2)
                _slots.Add(service.Type, _slots.Count);
        _blocks = _slots.Count > 0 && (composition.Cache == 1 || composition.Cache == 2 && _slots.Count > 8);
        if (!_blocks && !composition.Testing)
        {
            foreach (var service in _services)
                if (service is { Static: false, Shared: false, ValueType: false, Lifetime: 1, Disposable: false, Constructible: true, SingleConstructor: true })
                    _fused.Add(service.Type, _slots[service.Type]);
            if (_fused.Count != 0)
            {
                var services = _services.ToDictionary(s => s.Type);
                foreach (var slot in _fused)
                    RequiresContainer(slot.Key, services, new());
                _groupFused = _routes.Count == 1 && _fused.Count > 1 && _fused.Keys.All(type => services[type].EmptyConstructor);
                _fields.AppendLine("private readonly FusedSlots _sync = new(); private sealed class FusedSlots {");
                foreach (var slot in _fused)
                    _fields.AppendLine($"internal {slot.Key}? Slot{slot.Value};");
                _fields.AppendLine("}");
                if (_groupFused)
                {
                    _fields.AppendLine("private FusedSlots InitializeFused() { lock (_sync) {");
                    foreach (var slot in _fused)
                        _fields.AppendLine($"if (_sync.Slot{slot.Value} == null && _overrides?.Contains(typeof({slot.Key})) != true) Volatile.Write(ref _sync.Slot{slot.Value}, new {slot.Key}());");
                    _fields.AppendLine("return _sync; } }");
                }
            }
        }
        foreach (var service in _services)
            Register(service);
        for (var i = 0; i < _routes.Count; ++i)
        {
            var route = _routes[i];
            if (route.Family == Family.Stream)
                _routes[i] = Stream(route);
            else
                Dispatch(route);
        }
        foreach (var union in _unions.GroupBy(u => u.Type))
        {
            if (union.Count() != 1 || _routes.Any(r => r.Request.Type == union.Key))
                Reject($"Union {union.Key} conflicts with an existing registration.");
            else
                EmitUnion(union.Single());
        }
        DynamicDispatch();
        if (composition.GenerateTestProxy)
            EmitProxy(composition.Namespace, _api.ToString());
        var visibility = _routes.All(r => r.Request.IsPublic) ? "public" : "internal";
        var publishes = _routes.Any(r => r.Publish && r.Request.Strategy == null);
        var shareable = _services.Any(s => s.Shared);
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
            {{InterceptorAttribute}}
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
                    {{(_blocks ? "private ServiceCache _blocks; private IServiceProvider _sp => _blocks.Services;" : "private readonly IServiceProvider _sp;")}}
                    {{(shareable || _fused.Count != 0 ? "private readonly HashSet<Type>? _overrides;" : "")}}
                    {{(!_blocks && _slots.Count > _fused.Count ? "private readonly HashSet<Type>? _transients;" : "")}}
                    {{(publishes ? "private readonly PublishStrategy _strategy;" : "")}}
                    {{_fields}}
                    {{(composition.Telemetry ? "private readonly ZendiatorTelemetry _telemetry;" : "")}}
                    internal Mediator(IServiceProvider sp, HashSet<Type>? overrides, HashSet<Type>? transients, PublishStrategy strategy)
                    {
                        {{(_blocks ? $"_blocks = new(sp, transients, {_slots.Count});" : "_sp = sp;")}}
                        {{(composition.Telemetry ? "_telemetry = new(sp.GetService<global::Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger(\"Zendiator\"));" : "")}}
                        {{(shareable || _fused.Count != 0 ? "_overrides = overrides;" : "")}}
                        {{(!_blocks && _slots.Count > _fused.Count ? "_transients = transients;" : "")}}
                        {{(publishes ? "_strategy = strategy;" : "")}}
                    }
                    {{(shareable ? SharedAccessors : "")}}
                    public static IServiceCollection Register(IServiceCollection services, Action<ZendiatorConfiguration>? configure)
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

    private void Declare(string signature, Route[] routes, int? offset = null, StringBuilder? body = null)
    {
        var links = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string See(string id)
        {
            var cref = SecurityElement.Escape(id);
            if (seen.Add(id))
                links.AppendLine($"/// <seealso cref=\"{cref}\"/>");
            return $"<see cref=\"{cref}\"/>";
        }

        string MessageLink(Message message) =>
            message.Cref == null ? SecurityElement.Escape(message.Type) : See(message.Cref);

        string Path(Route route)
        {
            var steps = new List<string>();
            if (routes.Length > 1 || route.Publish)
                steps.Add(MessageLink(route.Request));
            if (!route.Request.Multi)
                steps.AddRange(route.Stages.Select(s => See(s.Cref)));
            var branches = new List<string>();
            foreach (var handler in route.Handlers)
            {
                var branch = new List<string>();
                if (route.Request.Multi)
                    branch.AddRange(route.Stages.Select(s => See(s.Cref)));
                branch.AddRange(handler.Stages.Select(s => See(s.Cref)));
                branch.Add(handler.ExplicitReceiver == null ? See(handler.Cref) : $"{See(handler.ExplicitReceiver)}.{See(handler.Cref)}");
                if (handler.Cascade != null)
                    foreach (var next in handler.Cascade.Messages.OrderByDescending(m => m.Delivery == Delivery.Outbox))
                        branch.Add($"Cascaded {next.Delivery} {MessageLink(next.Message)}");
                branches.Add(string.Join(" → ", branch));
            }
            if (branches.Count > 0)
                steps.Add(string.Join(" | ", branches));
            else if (!composition.PubSub)
                steps.Add("No subscribers");
            var path = string.Join(" → ", steps);
            var flags = string.Join(", ", Optimizations(route).Select(o => $"<c>{SecurityElement.Escape(o)}</c>"));
            return flags.Length == 0 ? path : path + " (" + flags + ")";
        }

        var summary = string.Join("<br/>", routes.Select(Path));
        var docs = $"/// <summary>{summary}</summary>\n{links}";
        _api.Append(docs).AppendLine(signature + ";");
        body ??= _body;
        body.Insert(offset ?? body.Length, docs);
    }

    private void Add(Message request, Family family, string result, IEnumerable<Handler> handlers)
    {
        var ordered = handlers.OrderBy(h => h.Order).ThenBy(h => h.Service.Type, StringComparer.Ordinal).ToArray();
        var route = new Route(request, family, result, ordered, Array.Empty<Stage>(), _routes.Count);
        var common = composition.Stages.Concat(request.Stages);
        if (!route.Publish && !request.Multi)
            common = common.Concat(ordered[0].Stages);
        var stages = PrepareStages(route, common).ToArray();
        for (var i = 0; i < ordered.Length; i++)
            ordered[i] = ordered[i] with
            {
                Stages = route.Publish || request.Multi ? new(PrepareStages(route, ordered[i].Stages)) : default
            };
        _routes.Add(route with
        {
            Stages = stages
        });
    }

    private IEnumerable<Stage> PrepareStages(Route route, IEnumerable<Stage> source)
    {
        var request = route.Request;
        foreach (var stage in source)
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
                Service = Close(route, stage.Service),
                Methods = new(stage.Methods.Where(m => m.Name is "Invoke" or "InvokeAsync" || Applies(route, m.Constraints))
                    .Where(m => m.Parameters.Count == 0 || request.Matches(Close(route, m.Parameters[0]).Replace("in ", "").TrimEnd('?')))
                    .OrderByDescending(m => m.Parameters.Count > 0 && Close(route, m.Parameters[0]).Replace("in ", "") == request.Type))
            };
            if (closed.Methods.Count == 0)
                continue;
            if (closed.Config != null)
            {
                var field = "_attribute" + _configs++;
                _fields.AppendLine($"private static readonly {closed.ConfigType} {field} = {closed.Config};");
                closed = closed with
                {
                    Config = field
                };
            }
            yield return closed;
        }
    }

    private static IEnumerable<Service> Services(Route route) => route.Stages.Select(s => s.Service)
        .Concat(route.Handlers.SelectMany(h => h.Stages.Select(s => s.Service).Append(h.Service)));

    private static Service Close(Route route, Service service) => service with
    {
        Type = Close(route, service.Type),
        Dependencies = new(service.Dependencies.Select(d => Close(route, d))),
        Children = new(service.Children.Select(d => Close(route, d)))
    };

    private static string Close(Route route, string type) =>
        type.Replace("$R", route.Request.Type).Replace("$T", route.Void ? "global::Zendiator.Unit" : route.Result);

    private static bool Applies(Route route, EquatableArray<string> constraints) => constraints.All(c =>
    {
        var constraint = Close(route, c.Substring(1));
        return c[0] == 'R' ? route.Request.Matches(constraint) :
            constraint == route.Result || route.Handlers.Any(h => h.ResultTraits.Contains(constraint));
    });

    private readonly Dictionary<string, string> _shared = new();

    private string RegisterShared(Service service)
    {
        var type = service.Type;
        if (_shared.TryGetValue(type, out var instance))
            return instance;
        if (service.Children.Count == 0)
        {
            _register.AppendLine($"r.Stateless<{type}>();");
            return _shared[type] = $"Shared<{type}>.Instance";
        }
        var arguments = string.Join(", ", service.Children.Select(RegisterShared));
        var holder = $"Shared{_shared.Count}";
        _fields.AppendLine($"private static class {holder} {{ internal static readonly {type} Instance = new({arguments}); }}");
        var parameters = string.Join(", ", service.Children.Select(c => $"sp.GetRequiredService<{c.Type}>()"));
        var types = string.Concat(service.Children.Select(c => $", typeof({c.Type})"));
        _register.AppendLine($"r.AddShared<{type}>(static _ => {holder}.Instance, static sp => new {type}({parameters}){types});");
        return _shared[type] = $"{holder}.Instance";
    }

    private bool RequiresContainer(string type, Dictionary<string, Service> services, HashSet<string> path)
    {
        if (!_fused.ContainsKey(type) || _container.Contains(type))
            return true;
        if (!path.Add(type))
        {
            Reject($"Circular scoped dependency on {type}.");
            return true;
        }
        foreach (var dependency in services[type].Dependencies)
            if (RequiresContainer(dependency.TrimEnd('?'), services, path))
                _container.Add(type);
        path.Remove(type);
        return _container.Contains(type);
    }

    private void Register(Service service)
    {
        var type = service.Type;
        if (!service.Constructible)
            Reject("No accessible public constructor for " + type + ".");
        var dependencies = string.Join(", ", service.Dependencies.Select(t => $"sp.GetRequiredService<{t.TrimEnd('?')}>()"));
        var lifetime = service.ExplicitLifetime ? $"(ServiceLifetime){service.Lifetime}" : "options.Lifetime ?? ServiceLifetime.Scoped";
        if (service.Boxed)
            _register.AppendLine($"r.AddValue<{type}>({lifetime}, static sp => new {type}({dependencies}));");
        else if (service.Shared)
            RegisterShared(service);
        else
        {
            if (_fused.TryGetValue(type, out var slot))
            {
                var activate = $"new {type}({dependencies})";
                var resolve = $"sp.GetRequiredService<IZendiator>() is Mediator owner ? owner.CreateFused{slot}() : {activate}";
                _register.AppendLine($"r.Fused<{type}>(options.Lifetime, {lifetime}, static sp => {resolve}, static sp => {activate});");
                var inputs = string.Join(", ", service.Dependencies.Select(d => _fused.TryGetValue(d.TrimEnd('?'), out var child)
                    ? $"GetFused{child}()" : $"_sp.GetRequiredService<{d.TrimEnd('?')}>()"));
                var direct = _container.Contains(type) ? "" : service.Dependencies.Count == 0
                    ? $"_overrides?.Contains(typeof({type})) != true ? CreateFused{slot}() : "
                    : $"_overrides == null ? CreateFused{slot}() : ";
                _fields.AppendLine($$"""
                    [MethodImpl(MethodImplOptions.AggressiveInlining)]
                    private {{type}} GetFused{{slot}}() => Volatile.Read(ref _sync.Slot{{slot}}) ?? ResolveFused{{slot}}();
                    [MethodImpl(MethodImplOptions.NoInlining)]
                    private {{type}} ResolveFused{{slot}}() => {{direct}}_sp.GetRequiredService<{{type}}>();
                    """);
                if (_groupFused)
                    _fields.AppendLine($"private {type} CreateFused{slot}() => InitializeFused().Slot{slot}!;");
                else
                    _fields.AppendLine($$"""
                    [MethodImpl(MethodImplOptions.NoInlining)]
                    private {{type}} CreateFused{{slot}}()
                    {
                        lock (_sync)
                        {
                            if (_sync.Slot{{slot}} is { } existing) return existing;
                            var created = new {{type}}({{inputs}});
                            Volatile.Write(ref _sync.Slot{{slot}}, created);
                            return created;
                        }
                    }
                    """);
            }
            else if (service.ExplicitLifetime && service.Lifetime == 1 && service.Dependencies.Count == 0)
                _register.AppendLine($"r.Scoped<{type}>();");
            else
            {
                var inputs = service.SingleConstructor ? string.Concat(service.Dependencies.Select(d => $", typeof({d.TrimEnd('?')})")) : "";
                _register.AppendLine($"r.Add({lifetime}, static sp => new {type}({dependencies}){inputs});");
            }
            if (!_blocks && !_fused.ContainsKey(type) && _slots.TryGetValue(type, out var index))
                _fields.AppendLine($"private {type}? _slot{index};");
        }
    }

    private string Receiver(Service service, string owner = "")
    {
        var type = service.Type;
        if (service.Static)
            return type;
        if (service.Boxed)
            return $"{owner}_sp.GetRequiredService(typeof({type}))";
        if (service.Shared)
            return service.Dependencies.Count == 0 ? $"{owner}Get<{type}>()" :
                $"({owner}_overrides?.Contains(typeof({type})) == true ? {owner}_sp.GetRequiredService<{type}>() : {_shared[type]})";
        if (_fused.TryGetValue(type, out var fused))
            return $"{owner}GetFused{fused}()";
        if (!_slots.TryGetValue(type, out var index))
            return $"{owner}_sp.GetRequiredService<{type}>()";
        return _blocks ? $"{owner}_blocks.GetOrResolve<{type}>({index})" :
            $"GetOrResolve({owner}_sp, ref {owner}_slot{index}, {owner}_transients)";
    }

    private static string Instance(Service service, string receiver) =>
        service.Boxed ? $"Unsafe.Unbox<{service.Type}>({receiver})" : receiver;

    private string Call(Handler handler, string request, string token, string? receiver = null, string owner = "")
    {
        receiver ??= Receiver(handler.Service, owner);
        receiver = handler.Contract != null ? $"(({handler.Contract}){receiver})" : Instance(handler.Service, receiver);
        var args = new List<string> { request };
        foreach (var argument in handler.Arguments)
            if (argument == "global::System.Threading.CancellationToken")
                args.Add(token);
            else
            {
                _requiresScope = true;
                args.Add($"{owner}_sp.GetRequiredService<{argument.TrimEnd('?')}>()");
            }
        var call = $"{receiver}.@{handler.Method}({string.Join(", ", args)})";
        if (!handler.ReturnsTask)
            return call;
        return handler.Result == "void" ? $"new ValueTask({call})" : $"new ValueTask<{handler.Cascade?.Envelope ?? handler.Result}>({call})";
    }
}
