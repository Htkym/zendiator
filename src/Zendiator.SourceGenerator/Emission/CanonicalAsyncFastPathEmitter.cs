using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Zendiator.SourceGenerator;

internal static class CanonicalAsyncFastPathEmitter
{
    internal static bool Supports(CanonicalCapabilityCompositionEmission c) =>
        c.Family == BoundDispatchFamily.SendAsync && c.HandlerFactory == null &&
        c.Hooks.All(h => h.Factory == null && h.Before is { Completion: BoundCompletionKind.Synchronous } &&
            h.Success == null && h.Exception == null && h.Finally == null);

    internal static void Emit(StringBuilder b, CanonicalSyncCompositionEmission registration,
        BoundAsyncCallTargetEmission? handlerTarget, IEnumerable<HookCapabilityEmission> beforeHooks)
    {
        var dependencies = CanonicalRouteDependenciesEmitter.Plan(registration, BoundDispatchFamily.SendAsync);
        var h = registration.Handler;
        var hooks = beforeHooks.ToArray();
        var generic = registration.Generic?.TypeParameters ?? "";
        var constraints = registration.Generic?.TypeConstraints ?? "";
        var result = h.Framework.Result(h.ResultName);
        b.AppendLine($$"""
            namespace {{registration.Namespace}}
            {
                public interface IZendiator
                {
                    {{result}} SendAsync{{generic}}({{h.PublicRequestName}} request, {{h.Framework.Token}} cancellationToken = default){{constraints}};
                }
                public sealed class Zendiator : IZendiator
                {
                    private readonly global::System.IServiceProvider _provider;
                    public Zendiator(global::System.IServiceProvider provider)
                    {
                        global::System.ArgumentNullException.ThrowIfNull(provider);
                        _provider = provider;
                    }
                    public {{result}} SendAsync{{generic}}({{h.PublicRequestName}} request, {{h.Framework.Token}} cancellationToken = default){{constraints}}
                    {
                        {{CanonicalCapabilitySourceEmitter.RequestGuard(h.RequestIsValueType, "global::System.ArgumentNullException.ThrowIfNull(request);")}}
                        cancellationToken.ThrowIfCancellationRequested();
            """);
        CanonicalRouteDependenciesEmitter.Acquire(b, dependencies);
        var request = "request";
        if (h.PublicRequestName == h.RequestName && hooks.Any(hook => hook.Before!.RequestName is { } name && name != h.RequestName))
        {
            request = "currentRequest";
            b.AppendLine("            var currentRequest = request;");
        }
        for (var i = 0; i < hooks.Length; i++)
        {
            var hook = hooks[i];
            b.AppendLine($$"""
                        var hook{{i}} = {{CanonicalRouteDependenciesEmitter.Receiver(dependencies, hook.HookName, hook.HookIsValueType)}};
                        {{request}} = Before{{i}}{{generic}}(hook{{i}}, {{request}}, cancellationToken);
                        {{CanonicalCapabilitySourceEmitter.RequestGuard(h.RequestIsValueType, request == "request"
                            ? "global::System.ArgumentNullException.ThrowIfNull(request);"
                            : "global::System.ArgumentNullException.ThrowIfNull(currentRequest, \"request\");")}}
                        cancellationToken.ThrowIfCancellationRequested();
                """);
        }
        b.AppendLine($$"""
                        var handler = {{CanonicalRouteDependenciesEmitter.Receiver(dependencies, h.HandlerName, h.HandlerIsValueType)}};
                        return Handle{{generic}}(handler, {{request}}, cancellationToken);
                    }
            """);
        CanonicalRouteDependenciesEmitter.Emit(b, dependencies);
        var token = h.Framework.Token;
        for (var i = 0; i < hooks.Length; i++)
        {
            var hook = hooks[i];
            var callback = hook.Before!;
            CanonicalAsyncCallEmitter.EmitCall(b, "Before" + i, callback.RequestName ?? h.RequestName, hook.HookIsValueType ? "object" : hook.HookName,
                callback.ContractName, callback.MethodName, callback.CallTarget,
                new[] { h.RequestName, token }, new[] { "request", "cancellationToken" }, generic, constraints);
        }
        CanonicalAsyncCallEmitter.EmitCall(b, "Handle", result, h.HandlerIsValueType ? "object" : h.HandlerName,
            h.ContractName, h.MethodName, handlerTarget, new[] { h.RequestName, token }, new[] { "request", "cancellationToken" }, generic, constraints);
        b.AppendLine("    }");
        CanonicalSyncSourceEmitter.EmitRegistrar(b, registration, BoundDispatchFamily.SendAsync);
        b.AppendLine("}");
    }
}
