using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion
{
    private const string Token = "global::System.Threading.CancellationToken";
    private static string Pool(bool noResult) =>
        "[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder" + (noResult ? "" : "<>") + "))]";

    private sealed record Step(int Index, Stage Stage, Callback? Before, Callback? After,
        Callback? Error, Callback? Finally, Callback? Around, Callback? Map, Callback? Filter, bool State)
    {
        internal string? Saved
        {
            get; init;
        }
        internal bool Owned => State && Before is { Disposable: true } or { AsyncDisposable: true };
        internal bool Protected => Error != null || Finally != null || Owned;
        internal bool CanShortCircuit => Before != null && (IsOutcome(Before.Result) || Before.Nullable && !State);
        internal string Variable => "s" + Index;
        internal string Local => "state" + Index;
        internal string Exception => "error" + Index;
    }

    private static bool IsOutcome(string type) => type.StartsWith("global::Zendiator.UnionOutcome<", StringComparison.Ordinal);

    private Step[] BindStages(Route route)
    {
        var steps = route.Stages.Select((s, i) => Bind(route, s, i)).ToArray();
        var replaced = false;
        for (var i = steps.Length - 1; i >= 0; --i)
        {
            var step = steps[i];
            if (step.Around != null)
                replaced = false;
            if (replaced && (step.After?.Parameters.Count > 0 || step.Error?.Parameters.Count > 0 ||
                step.Finally?.Parameters.Count > 0 || step.Map?.Parameters.Count > 0 || step.Filter?.Parameters.Count > 0))
                steps[i] = step with
                {
                    Saved = "saved" + i
                };
            replaced |= step.Before?.Result == route.Request.Type;
        }
        return steps;
    }

    private Step Bind(Route route, Stage stage, int index)
    {
        Callback? Find(string name)
        {
            var method = (route.Async ? stage.Methods.FirstOrDefault(m => m.Name == name + "Async") : null)
                ?? stage.Methods.FirstOrDefault(m => m.Name == name);
            if (!route.Async && method?.Awaits == true)
                Reject($"Asynchronous callback {stage.Service.Type}.{method.Name} needs an asynchronous route.");
            return method == null ? null : method with
            {
                Result = Close(route, method.Result),
                Parameters = new(method.Parameters.Select(t => Close(route, t)))
            };
        }
        var before = Find("Before");
        var after = Find("After");
        var error = Find("OnError");
        var finish = Find("Finally");
        var state = before != null && before.Result != "void" && before.Result != route.Request.Type && !IsOutcome(before.Result) &&
            (!before.Nullable || before.Disposable || before.AsyncDisposable ||
                after?.Parameters.Contains(before.Result) == true || error?.Parameters.Contains(before.Result) == true ||
                finish?.Parameters.Contains(before.Result) == true);
        var step = new Step(index, stage, before, after, error, finish, Find("Invoke"), Find("Map"), Find("Accept"), state);
        if (route.Family == Family.Stream && before != null && !state &&
            (before.Nullable || IsOutcome(before.Result)))
            Reject("A stream has no response union to receive a validation error.", "ZEN2010");
        if (step.Around == null && step.Before == null && step.After == null && step.Error == null && step.Finally == null &&
            (route.Family != Family.Stream || step.Map == null && step.Filter == null))
            Reject($"No compatible lifecycle method on {stage.Service.Type} for {route.Method}({route.Request.Type}).");
        if (step.Around != null && (route.Publish || route.Family == Family.Stream || step.Before != null || step.After != null || step.Error != null || step.Finally != null))
            Reject($"Use a separate around middleware for Send on {stage.Service.Type}.");
        return step;
    }

    private string Invoke(Route route, Step step, Callback method, string token = "token", string? item = null, bool raw = false,
        string? target = null)
    {
        var request = method == step.Before ? "request" : step.Saved ?? "request";
        var args = new List<string>();
        var resultUsed = false;
        for (var i = 0; i < method.Parameters.Count; i++)
        {
            var parameter = method.Parameters[i];
            var type = parameter.Replace("in ", "").TrimEnd('?');
            string value;
            var converted = i == 0 && type != route.Request.Type && route.Request.Matches(type);
            if (i == 0 && (type == route.Request.Type || converted))
                value = converted ? $"({type}){request}" : request;
            else if (type == Token)
                value = token;
            else if (type == "global::System.Exception")
                value = step.Exception + (method == step.Error ? "!" : "");
            else if (type == "global::Zendiator.SendExitInfo")
                value = $"new SendExitInfo({step.Exception} is null, {step.Exception})";
            else if (step.Stage.ConfigType == type)
                value = step.Stage.Config!;
            else if (!resultUsed && type == route.Result.TrimEnd('?') && (item != null || method == step.After && !route.Void && route.Family != Family.Stream))
            {
                resultUsed = true;
                value = item ?? "result";
            }
            else if (step.State && step.Before?.Result.TrimEnd('?') == type)
                value = step.Local;
            else if (i > 0 && method.Injectable[i] && type != route.Result.TrimEnd('?') && type != step.Before?.Result.TrimEnd('?'))
            {
                _requiresScope = true;
                var owner = route.Family == Family.Stream ? "Parent." : "";
                var resolve = method.Optional[i] ? "GetService" : "GetRequiredService";
                args.Add($"{owner}_sp.{resolve}<{type}>()");
                continue;
            }
            else
            {
                Reject($"Unsupported parameter {parameter} in {step.Stage.Service.Type}.{method.Name}.");
                value = "default!";
            }
            args.Add((!converted && parameter.StartsWith("in ", StringComparison.Ordinal) ? "in " : "") + value);
        }
        var generic = method.Arity switch
        {
            0 => "",
            1 => $"<{route.Request.Type}>",
            _ => $"<{route.Request.Type}, {(route.Void ? "Unit" : route.Result)}>"
        };
        var receiver = method.Static ? step.Stage.Service.Type : Instance(step.Stage.Service, target ?? step.Variable);
        var expression = $"{receiver}.{method.Name}{generic}({string.Join(", ", args)})";
        return method.Awaits && !raw ? $"await {expression}.ConfigureAwait(false)" : expression;
    }

    private int _branch;

    private void Dispatch(Route route, string? branch = null, bool subscriberOnly = false)
    {
        if (route.Publish)
        {
            for (var i = 0; i < route.Handlers.Length; ++i)
            {
                var subscriber = route.Handlers[i];
                if (subscriber.Stages.Count == 0)
                    continue;
                var family = subscriber.Family == Family.PublishAsync ? Family.SendAsync : Family.Send;
                var id = _routes.Count + _branch++;
                Dispatch(new(route.Request, family, "void", new[] { subscriber }, subscriber.Stages.ToArray(),
                    id), $"Subscriber{route.Index}_{i}", subscriberOnly: true);
                if (_split.Contains(id))
                    _split.Add(route.Index);
            }
        }
        if (route.Request.Multi && !route.Publish)
        {
            Multi(route);
            return;
        }
        var steps = BindStages(route);
        var sharedCascade = route.Cascade != null && steps.Any(s => s.Around != null);
        if (sharedCascade)
            _fields.AppendLine($"private sealed class Pending{route.Index} {{ internal {route.Cascade!.Envelope}? Value; }}");
        var offset = _body.Length;
        string? declaration = null;
        var start = 0;
        while (true)
        {
            var around = steps.Skip(start).FirstOrDefault(s => s.Around != null);
            var hooks = steps.Skip(start).Take((around?.Index ?? steps.Length) - start).ToArray();
            var wrapped = start != 0;
            var name = wrapped ? $"Run{route.Index}_{start}" : branch ?? route.Method;
            var measured = !wrapped && composition.Telemetry && !subscriberOnly;
            var awaits = route.Async && (route.Publish || route.Cascade != null ||
                hooks.Any(s => s.Before?.Awaits == true || s.After != null || s.Protected));
            var strategy = route.Publish ? ", PublishStrategy? strategy = null" : "";
            var signature = $"{route.Return} {name}({(route.Async || wrapped ? "" : "in ")}{route.Request.Type} request, CT token = default{strategy})";
            if (!wrapped && branch == null)
                declaration = signature;
            if (measured)
            {
                var call = $"Core{route.Index}(request, token{(route.Publish ? ", strategy" : "")})";
                var prefix = route.Void && !route.Async ? "" : "return ";
                _body.AppendLine("[MethodImpl(MethodImplOptions.AggressiveInlining)]");
                _body.AppendLine((branch == null ? "public " : "private ") + signature + " {");
                _body.AppendLine($"if (!_telemetry.HasListeners()) {{ {prefix}{call};{(prefix == "" ? " return;" : "")} }}");
                _body.AppendLine($"{prefix}Trace{route.Index}(request, token{(route.Publish ? ", strategy" : "")}); }}");
                if (route.Async)
                    _body.AppendLine(Pool(route.Void));
                _body.AppendLine((route.Async ? "private async " : "private ") + signature.Replace(" " + name + "(", $" Trace{route.Index}(") + " {");
                Telemetry(route, _body);
                _body.AppendLine((route.Void ? "" : "return ") + (route.Async ? $"await {call}.ConfigureAwait(false);" : call + ";") + " }");
                signature = signature.Replace(" " + name + "(", $" Core{route.Index}(");
            }
            if (sharedCascade && wrapped)
                signature = signature.Replace("CT token = default", $"CT token, Pending{route.Index} cascade");
            if (route.Cascade == null && route.Family is Family.SendAsync or Family.Send && hooks.Length == 0 && around == null &&
                !route.Request.Bases.Contains("class") &&
                route.Handlers[0].Service is { Static: false, ValueType: false } service &&
                (_slots.TryGetValue(service.Type, out var slot) && _blocks || service.Shared && service.Dependencies.Count == 0))
            {
                var receiver = service.Shared ? $"Get<{service.Type}>(token)" : $"_blocks.GetOrResolve<{service.Type}>({slot}, token)";
                var call = Call(route.Handlers[0], Argument(route, route.Handlers[0]), "token", receiver);
                _body.AppendLine((wrapped || measured || branch != null ? "private " : "public ") + signature + " => " + call + ";");
                break;
            }
            if (route.Cascade == null && CanSplit(route, hooks, around, awaits))
            {
                Split(route, hooks, (wrapped || measured || branch != null ? "private " : "public ") + signature);
                break;
            }
            if (awaits)
                _body.AppendLine(Pool(route.Void));
            var simple = route.Cascade == null && !awaits && !route.Publish && around == null &&
                hooks.All(s => s.Before != null && s.After == null && !s.Protected);
            var shared = simple && hooks.Any(s => !s.Stage.Service.Static) && hooks.Select(s => s.Stage.Service)
                .Append(route.Handlers[0].Service).All(s => s.Shared && !s.ValueType && s.Dependencies.Count == 0);
            if (simple && hooks.Length > 0)
                _body.AppendLine("[MethodImpl(MethodImplOptions.AggressiveInlining)]");
            var transform = !route.Async && !wrapped && hooks.Any(s => s.Before?.Result == route.Request.Type);
            var implementation = transform ? signature.Replace(" request,", " input,") : signature;
            _body.AppendLine((wrapped || measured || branch != null ? "private " : "public ") + (awaits ? "async " : "") + implementation + " {");
            if (transform)
                _body.AppendLine("var request = input;");
            Guard(route, !shared);
            if (sharedCascade)
                _body.AppendLine(wrapped ? "cascade.Value = null; try {" : $"var cascade = new Pending{route.Index}();");
            else if (route.Cascade != null)
                _body.AppendLine($"{route.Cascade.Envelope} completed;");
            if (shared)
            {
                _body.AppendLine("if (_overrides == null && !token.CanBeCanceled) {");
                foreach (var hook in hooks)
                    Enter(route, hook, false, true);
                var handler = route.Handlers[0];
                var direct = Call(handler, Argument(route, handler), "default(CT)", SharedReceiver(handler.Service));
                _body.AppendLine(route.Void && !route.Async ? direct + "; return; }" : "return " + direct + "; }");
                var fallback = $"Custom{route.Index}_{start}";
                var invoke = $"{fallback}(request, token);";
                _body.AppendLine((route.Void && !route.Async ? "" : "return ") + invoke + " }");
                _body.AppendLine($"private {route.Return} {fallback}({route.Request.Type} request, CancellationToken token) {{ token.ThrowIfCancellationRequested();");
            }
            var needsResult = !route.Void && (!route.Async || awaits);
            if (needsResult)
                _body.AppendLine($"{route.Value} result;");
            foreach (var step in hooks)
                Enter(route, step, awaits);
            if (route.Publish)
                Publish(route);
            else
            {
                var expression = around == null ? Call(route.Handlers[0], Argument(route, route.Handlers[0]), "token") : Around(route, around);
                var direct = !awaits && route.Async;
                if (route.Cascade != null && around == null)
                    CaptureCascade(route, expression, sharedCascade);
                else if (direct)
                    _body.AppendLine("return " + expression + ";");
                else
                {
                    if (!route.Void)
                        _body.Append("result = ");
                    _body.AppendLine((awaits ? $"await {expression}.ConfigureAwait(false)" : expression) + ";");
                }
            }
            var noEarlyReturn = route.Family == Family.SendAsync && route.Cascade == null && !hooks.Any(s => s.CanShortCircuit);
            foreach (var step in hooks.AsEnumerable().Reverse())
            {
                if (step.After != null)
                {
                    if (step.After.Result != "void")
                        _body.Append("result = ");
                    _body.AppendLine(Invoke(route, step, step.After) + ";");
                }
                Exit(route, step, noEarlyReturn: noEarlyReturn);
            }
            if (route.Cascade != null && !wrapped)
                DeliverCascade(route, sharedCascade);
            if (needsResult)
                _body.AppendLine("return result;");
            if (sharedCascade && wrapped)
                _body.AppendLine("} catch { cascade.Value = null; throw; }");
            _body.AppendLine("}");
            if (around == null)
                break;
            Continuation(route, around.Index + 1);
            start = around.Index + 1;
        }
        if (declaration != null)
            Declare(declaration, [route], offset);
    }

    private static string SharedReceiver(Service service) =>
        service.Static ? service.Type : $"Shared<{service.Type}>.Instance";

    private void Enter(Route route, Step step, bool awaits, bool shared = false)
    {
        BeginStep(route, step, shared);
        if (step.Before != null)
            ApplyBefore(route, step, Invoke(route, step, step.Before), awaits, shared);
    }

    private void BeginStep(Route route, Step step, bool shared = false, bool split = false, bool resumed = false, bool acquired = false)
    {
        if (!resumed && !step.Stage.Service.Static)
            _body.AppendLine($"var {step.Variable} = {(shared ? SharedReceiver(step.Stage.Service) : Receiver(step.Stage.Service))};");
        var before = step.Before;
        if (!resumed && step.Saved != null)
            _body.AppendLine($"var {step.Saved} = request;");
        if (!acquired && step.State)
            _body.AppendLine($"{before!.Result} {step.Local} = default!;");
        if (step.Owned)
            _body.AppendLine($"bool acquired{step.Index} = {(acquired ? "true" : "false")};");
        if (split && (step.Finally != null || step.Owned))
            _body.AppendLine($"var handedOff{step.Index} = false;");
        if (step.Protected)
        {
            if (step.Finally != null || step.Error != null)
                _body.AppendLine($"Exception? {step.Exception} = null;");
            _body.AppendLine("try {");
        }
    }

    private void ApplyBefore(Route route, Step step, string call, bool awaits, bool shared = false, bool split = false)
    {
        var before = step.Before!;
        if (step.CanShortCircuit)
        {
            var outcome = IsOutcome(before.Result);
            var type = outcome ? before.Result.Substring(0, before.Result.Length - 1).Substring(before.Result.IndexOf('<') + 1) : before.Result.TrimEnd('?');
            if (!route.Handlers.Any(h => h.Cases.Contains(type)))
            {
                _issues.Add(composition.Site with
                {
                    Id = "ZEN2010",
                    Message = $"Response {route.Result} must include the short-circuit case {type}.",
                    MissingCase = (route.Result, type)
                });
                return;
            }
            var validation = "failure" + step.Index;
            _body.AppendLine($"if ({call} is {(outcome ? "{ HasValue: true, Value: var " + validation + " }" : "{ } " + validation)})");
            var result = $"new {route.Result}({validation})";
            _body.AppendLine(route.Async && !awaits ? $"return new({result});" : $"return {result};");
        }
        else
        {
            if (before.Result == route.Request.Type && step.Saved != null)
                _body.Append(step.Saved + " = ");
            if (before.Result != "void")
                _body.Append(before.Result == route.Request.Type ? "request = " : step.Local + " = ");
            _body.AppendLine(call + ";");
            if (step.Owned)
                _body.AppendLine($"acquired{step.Index} = true;");
            if (before.Result == route.Request.Type && route.Request.Bases.Contains("class"))
                _body.AppendLine("ArgumentNullException.ThrowIfNull(request);");
        }
        if (!shared)
            _body.AppendLine((split ? "if (cancellable) " : "") + "token.ThrowIfCancellationRequested();");
    }

    private void Exit(Route route, Step step, bool split = false, bool noEarlyReturn = false)
    {
        if (!step.Protected)
            return;
        _body.AppendLine("}");
        if (step.Error != null || step.Finally != null)
        {
            _body.AppendLine($"catch (Exception e{step.Index}) {{ {step.Exception} = e{step.Index};");
            if (noEarlyReturn && !step.Owned && step.Error?.Awaits == true && step.Finally?.Awaits == true)
            {
                if (!route.Void)
                    _body.AppendLine("result = default!;");
                _body.AppendLine($"try {{ {Invoke(route, step, step.Error)}; }}");
                _body.AppendLine($"catch (Exception replacement) {{ {step.Exception} = replacement; }} }}");
                _body.AppendLine(Invoke(route, step, step.Finally) + ";");
                _body.AppendLine($"if ({step.Exception} is not null) global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw({step.Exception});");
                return;
            }
            if (step.Error != null)
            {
                if (step.Finally != null)
                    _body.AppendLine("try {");
                _body.AppendLine(Invoke(route, step, step.Error) + ";");
                if (step.Finally != null)
                    _body.AppendLine($"}} catch (Exception replacement) {{ {step.Exception} = replacement; throw; }}");
            }
            _body.AppendLine("throw; }");
        }
        var dispose = DisposeState(route, step);
        if (step.Finally == null && dispose == null)
            return;
        _body.AppendLine("finally {");
        if (split)
            _body.AppendLine($"if (!handedOff{step.Index}) {{");
        if (step.Finally != null)
        {
            if (dispose != null)
                _body.AppendLine("try {");
            _body.AppendLine(Invoke(route, step, step.Finally) + ";");
            if (dispose != null)
                _body.AppendLine("} finally {");
        }
        if (dispose != null)
        {
            _body.AppendLine(dispose);
            if (step.Finally != null)
                _body.AppendLine("}");
        }
        _body.AppendLine(split ? "} }" : "}");
    }

    private string? DisposeState(Route route, Step step)
    {
        if (!step.Owned)
            return null;
        if (route.Async && step.Before!.AsyncDisposable)
            return $"if (acquired{step.Index}) await ZendiatorRuntime.ReleaseAsync({step.Local}!).ConfigureAwait(false);";
        if (step.Before!.Disposable)
            return $"if (acquired{step.Index}) ZendiatorRuntime.Release({step.Local}!);";
        if (step.Before.AsyncDisposable)
            Reject("An async-only state needs an asynchronous route.");
        return null;
    }

    private string Around(Route route, Step step)
    {
        var method = step.Around!;
        var receiver = Receiver(step.Stage.Service);
        receiver = method.Contract != null ? $"(({Close(route, method.Contract)}){receiver})" : Instance(step.Stage.Service, receiver);
        var expression = $"{receiver}.{method.Name}(request, new Next{route.Index}_{step.Index + 1}(this{(route.Cascade == null ? "" : ", cascade")}), token)";
        return route.Void && route.Async ? $"Ignore({expression})" : expression;
    }

    private void Continuation(Route route, int start)
    {
        var tag = $"{route.Index}_{start}";
        var request = route.Request.Type;
        var result = route.Void ? "Unit" : route.Result;
        var continuation = route.Async ? "IContinuation" : "ISyncContinuation";
        var signature = route.Async ? $"ValueTask<{result}> InvokeAsync(" : $"{result} Invoke(" + (route.Request.RefLike ? "scoped " : "");
        var call = $"owner.Run{tag}(request, token{(route.Cascade == null ? "" : ", cascade")})";
        var pending = route.Cascade == null ? "" : $", Pending{route.Index} cascade";
        _body.AppendLine($"private readonly struct Next{tag}(Mediator owner{pending}) : {continuation}<{request}, {result}> {{");
        _body.AppendLine($"public {signature}{request} request, CancellationToken token)");
        if (!route.Void)
            _body.AppendLine($"=> {call};");
        else
            _body.AppendLine(route.Async ? $"=> AsUnit({call});" : $"{{ {call}; return default; }}");
        _body.AppendLine("}");
    }

    private void Guard(Route route, bool checkCancellation = true)
    {
        if (route.Request.Bases.Contains("class"))
            _body.AppendLine("ArgumentNullException.ThrowIfNull(request);");
        if (checkCancellation)
            _body.AppendLine("token.ThrowIfCancellationRequested();");
    }

    private void Multi(Route route)
    {
        var branches = new List<string>();
        foreach (var handler in route.Handlers)
        {
            var id = _routes.Count + _branch++;
            var name = "Branch" + id;
            Dispatch(route with
            {
                Index = id,
                Request = route.Request with
                {
                    Multi = false
                },
                Handlers = new[] { handler },
                Stages = route.Stages.Concat(handler.Stages).ToArray()
            }, name);
            if (_split.Contains(id))
                _split.Add(route.Index);
            branches.Add(name + "(request, token)");
        }
        var signature = $"{route.Return} {route.Method}({(route.Async ? "" : "in ")}{route.Request.Type} request, CancellationToken token = default)";
        Declare(signature, [route]);
        if (route.Async)
            _body.AppendLine(Pool(route.Void));
        _body.AppendLine($"public {(route.Async ? "async " : "")}{signature} {{");
        Guard(route);
        if (!route.Async && !route.Void)
        {
            _body.AppendLine($"var result = new {route.Result}[{branches.Count}]; SendAll(request, result, token); return result; }}");
            signature = $"int SendAll(in {route.Request.Type} request, Span<{route.Result}> destination, CancellationToken token)";
            Declare(signature, [route]);
            _body.AppendLine($"public {signature} {{");
            Guard(route);
            _body.AppendLine($"if (destination.Length < {branches.Count}) throw new ArgumentException(\"Destination too short.\", nameof(destination));");
        }
        else if (!route.Void)
            _body.AppendLine($"var result = new {route.Result}[{branches.Count}];");
        for (var i = 0; i < route.Handlers.Length; i++)
        {
            var call = branches[i];
            if (!route.Void)
                _body.Append(route.Async ? $"result[{i}] = " : $"var result{i} = ");
            _body.AppendLine(route.Async ? $"await {call}.ConfigureAwait(false);" : call + ";");
        }
        if (!route.Async && !route.Void)
        {
            for (var i = 0; i < branches.Count; i++)
                _body.AppendLine($"destination[{i}] = result{i};");
            _body.AppendLine($"return {branches.Count};");
        }
        else if (!route.Void)
            _body.AppendLine("return result;");
        _body.AppendLine("}");
    }

    private static string Argument(Route route, Handler handler) =>
        handler.Request.Type == route.Request.Type ? "request" : $"({handler.Request.Type})request";

    private void Publish(Route route)
    {
        var fallback = route.Request.Strategy is int strategy ? $"(PublishStrategy){strategy}" : "_strategy";
        _body.AppendLine($"var mode = strategy ?? {fallback};");
        _body.AppendLine("if ((uint)mode > 2) throw new ArgumentOutOfRangeException(nameof(strategy));");
        if (route.Handlers.Length == 0)
        {
            if (composition.PubSub)
                Forward(route);
            else if (route.Async)
                _body.AppendLine("await ValueTask.CompletedTask;");
            return;
        }
        if (route.Async)
            _body.AppendLine($"var batch = new PublishBatch({route.Handlers.Length});");
        else
            _body.AppendLine("List<Exception>? failures = null;");
        for (var i = 0; i < route.Handlers.Length; ++i)
        {
            var subscriber = route.Handlers[i];
            var call = subscriber.Stages.Count == 0
                ? Call(subscriber, Argument(route, subscriber), "token")
                : $"Subscriber{route.Index}_{i}(request, token)";
            _body.AppendLine("if (mode == PublishStrategy.SequentialStopOnFirstError) token.ThrowIfCancellationRequested();");
            _body.AppendLine("try {");
            if (subscriber.Family == Family.PublishAsync)
                _body.AppendLine($"if (mode == PublishStrategy.ParallelWhenAll) batch.Add({call}); else await {call}.ConfigureAwait(false);");
            else
                _body.AppendLine(call + ";");
            _body.AppendLine("} catch (Exception failure) when (mode != PublishStrategy.SequentialStopOnFirstError) {");
            _body.AppendLine(route.Async ? "batch.Fail(failure);" : "(failures ??= []).Add(failure);");
            _body.AppendLine("}");
        }
        _body.AppendLine(route.Async ? "await batch.CompleteAsync().ConfigureAwait(false);" :
            "if (failures != null) throw new AggregateException(failures);");
        if (composition.PubSub)
            Forward(route);
    }

    private void Forward(Route route)
    {
        var publisher = $"global::Zendiator.PubSub.I{(route.Async ? "" : "Sync")}Publisher<{route.Request.Type}>";
        var field = "_topic" + route.Index;
        _fields.AppendLine($"private {publisher}? {field};");
        var receiver = $"({field} ??= _sp.GetRequiredService<{publisher}>())";
        _body.AppendLine(route.Async ? $"await {receiver}.PublishAsync(request, token, mode).ConfigureAwait(false);" :
            $"{receiver}.Publish(in request, token, mode);");
    }
}
