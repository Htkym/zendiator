using System;
using System.Linq;
using System.Text;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion
{
    private Route Stream(Route route)
    {
        var handler = route.Handlers.Single();
        if (handler.RequirePooledStream && handler.IteratorFallbackReason != null)
            Reject($"Cannot pool {handler.Service.Type}.{handler.Method}: {handler.IteratorFallbackReason}", "ZEN2020");
        var name = "Cursor" + route.Index;
        var steps = BindStages(route);
        var request = route.Request.Type;
        var item = route.Result;
        var transforms = steps.AsEnumerable().Reverse().Where(s => s.Map != null || s.Filter != null).ToList();
        var output = transforms.LastOrDefault(s => s.Map != null)?.Map?.Result ?? item;
        var enumerable = $"global::Zendiator.Streaming.PooledStream<{request}, {output}>";
        foreach (var method in new[] { "StreamAsync", "StreamSource" })
        {
            var signature = $"{enumerable} {method}({request} request, CancellationToken token = default)";
            _api.AppendLine(signature + ";");
            _body.AppendLine($"public {signature} {{");
            if (route.Request.Bases.Contains("class"))
                _body.AppendLine("ArgumentNullException.ThrowIfNull(request);");
            _body.AppendLine($"return new(this, request, token, static () => {name}.Rent()); }}");
        }
        _body.AppendLine($"private sealed class {name} : global::Zendiator.Streaming.PooledStreamCursor<{request}, {output}, {name}> {{");
        _body.AppendLine("private Mediator Parent => (Mediator)Owner;");
        var open = new StringBuilder();
        var clear = new StringBuilder();
        var close = new StringBuilder();
        if (composition.Telemetry)
        {
            _body.AppendLine("private ZendiatorTelemetry.Measurement _measurement;");
            open.AppendLine($"_measurement = Parent._telemetry.Start(\"Zendiator.{route.Request.Name}\");");
            clear.AppendLine("_measurement = default;");
        }
        string Resolve(Service service) => Receiver(service, "Parent.");
        var lifecycle = steps.Where(s => s.Protected || s.After != null).ToArray();
        if (lifecycle.Length != 0)
        {
            _body.AppendLine("private int _entered;");
            clear.AppendLine("_entered = 0;");
        }
        if (steps.Length != 0)
            open.AppendLine("var request = Request;");
        foreach (var step in steps)
        {
            if (!step.Stage.Service.Static)
            {
                _body.AppendLine($"private {(step.Stage.Service.Boxed ? "object" : step.Stage.Service.Type)} {step.Variable} = default!;");
                open.AppendLine($"{step.Variable} = {Resolve(step.Stage.Service)};");
                clear.AppendLine($"{step.Variable} = default!;");
            }
            if (step.Saved != null)
            {
                _body.AppendLine($"private {request} {step.Saved} = default!;");
                open.AppendLine($"{step.Saved} = request;");
                clear.AppendLine($"{step.Saved} = default!;");
            }
            if (step.Protected || step.After != null)
                open.AppendLine($"_entered = {step.Index + 1};");
            if (step.Before is not { } before)
                continue;
            var call = Invoke(route, step, before, token: "Token");
            if (before.Result == request)
            {
                if (step.Saved != null)
                    open.Append(step.Saved + " = ");
                open.Append("Request = request = ");
            }
            else if (before.Result != "void")
            {
                _body.AppendLine($"private {before.Result} {step.Local} = default!;");
                open.Append(step.Local + " = ");
                clear.AppendLine(step.Local + " = default!;");
            }
            open.AppendLine(call + ";");
            if (before.Result == request && route.Request.Bases.Contains("class"))
                open.AppendLine("ArgumentNullException.ThrowIfNull(request);");
            if (step.Owned)
            {
                _body.AppendLine($"private bool acquired{step.Index};");
                open.AppendLine($"acquired{step.Index} = true;");
                clear.AppendLine($"acquired{step.Index} = false;");
            }
            open.AppendLine("Token.ThrowIfCancellationRequested();");
        }
        if (handler.Iterator != null)
        {
            if (!handler.Service.Static)
                open.AppendLine($"_ = {Resolve(handler.Service)};");
            _body.AppendLine(handler.Iterator);
        }
        else
        {
            _body.AppendLine($"private {handler.Cursor ?? $"IAsyncEnumerator<{item}>"} _source = default!;");
            _body.AppendLine("private bool _opened;");
            var call = Call(handler, "Request", "Token", owner: "Parent.");
            open.AppendLine(handler.Cursor == null ? $"_source = {call}.GetAsyncEnumerator(Token);" : $"_source = await {call}.ConfigureAwait(false);");
            open.AppendLine("_opened = true;");
            clear.AppendLine("_opened = false; _source = default!;");
            close.AppendLine("if (_opened) await _source.DisposeAsync().ConfigureAwait(false);");
            _body.AppendLine($"private {item} IteratorCurrent => _source.Current;");
            _body.AppendLine("private ValueTask<bool> IteratorNextAsync() => _source.MoveNextAsync();");
        }
        var synchronous = transforms.All(s => s.Filter?.Awaits != true && s.Map?.Awaits != true);
        var inline = handler.ContextFree && synchronous && transforms.All(s => s.Map?.ContextFree != false && s.Filter?.ContextFree != false);
        if (inline)
            _body.AppendLine("protected override bool IsolatesExecutionContext => false;");
        if (synchronous)
            _body.AppendLine("protected override ValueTask<bool> MoveNextCoreAsync() => IteratorNextAsync();");
        if (transforms.Count == 0)
        {
            _body.AppendLine($"protected override {item} CurrentCore => IteratorCurrent;");
        }
        else
        {
            _body.AppendLine($"public {name}() => UsesBufferedCurrent = true;");
            _body.AppendLine($"protected override {output} CurrentCore => BufferedCurrent;");
            var repeated = inline ? transforms.Where(s => !s.Stage.Service.Static && !s.Stage.Service.ValueType)
                .GroupBy(s => s.Stage.Service.Type)
                .SelectMany(group => group.Skip(1).Select(s => (s.Variable, First: group.First().Variable)))
                .ToDictionary(pair => pair.Variable, pair => pair.First) : null;
            if (repeated is { Count: > 0 })
            {
                _body.AppendLine("private bool _sharedTransforms;");
                open.AppendLine("_sharedTransforms = " + string.Join(" && ", repeated.Select(pair => $"ReferenceEquals({pair.Key}, {pair.Value})")) + ";");
                _body.AppendLine("[MethodImpl(MethodImplOptions.AggressiveInlining)]");
                _body.AppendLine("protected override bool TryAcceptCurrent() => _sharedTransforms ? Transform(true) : Transform(false);");
                _body.AppendLine("[MethodImpl(MethodImplOptions.AggressiveInlining)]");
                _body.AppendLine("private bool Transform(bool shared) { var request = Request; var item = IteratorCurrent;");
            }
            else if (synchronous)
                _body.AppendLine("protected override bool TryAcceptCurrent() { var request = Request; var item = IteratorCurrent;");
            else
            {
                if (handler.Iterator != null)
                    _body.AppendLine("protected override bool WrapsItems => true;");
                _body.AppendLine(Pool(false));
                _body.AppendLine("protected override async ValueTask<bool> MoveNextCoreAsync() { var request = Request;");
                _body.AppendLine("while (await IteratorNextAsync().ConfigureAwait(false)) { var item = IteratorCurrent;");
            }
            var current = "item";
            foreach (var step in transforms)
            {
                var target = repeated != null && repeated.TryGetValue(step.Variable, out var first)
                    ? $"(shared ? {first} : {step.Variable})" : null;
                if (step.Filter != null)
                    _body.AppendLine($"if (!({Invoke(route, step, step.Filter, token: "Token", item: current, target: target)})) {(synchronous ? "return false" : "continue")};");
                if (step.Map != null)
                {
                    var next = "item" + step.Index;
                    _body.AppendLine($"var {next} = {Invoke(route, step, step.Map, token: "Token", item: current, target: target)};");
                    current = next;
                    route = route with
                    {
                        Result = step.Map.Result
                    };
                }
            }
            _body.AppendLine($"BufferedCurrent = {current}; return true; }}");
            if (!synchronous)
                _body.AppendLine("return false; }");
        }
        if (lifecycle.Length != 0)
        {
            close.Insert(0, "var request = Request; var original = error; try {\n");
            close.AppendLine("} catch (Exception cleanup) { error = cleanup; }");
            foreach (var step in lifecycle.AsEnumerable().Reverse())
            {
                close.AppendLine($"if (_entered > {step.Index}) {{ Exception? {step.Exception} = error;");
                if (step.After != null)
                    close.AppendLine($"if (error == null) try {{ {Invoke(route, step, step.After, token: "Token")}; }} catch (Exception replacement) {{ {step.Exception} = error = replacement; }}");
                if (step.Error != null)
                    close.AppendLine($"if (error != null) try {{ {Invoke(route, step, step.Error, token: "Token")}; }} catch (Exception replacement) {{ {step.Exception} = error = replacement; }}");
                if (step.Finally != null)
                    close.AppendLine($"try {{ {Invoke(route, step, step.Finally, token: "Token")}; }} catch (Exception replacement) {{ error = replacement; }}");
                if (DisposeState(route, step) is { } dispose)
                    close.AppendLine($"try {{ {dispose} }} catch (Exception replacement) {{ error = replacement; }}");
                close.AppendLine("}");
            }
            close.AppendLine("if (error != null && error != original) global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);");
        }
        if (composition.Telemetry)
        {
            close.Insert(0, "try {\n");
            close.AppendLine("} finally { _measurement.Dispose(); }");
        }
        Lifecycle("OpenAsync()", open);
        Lifecycle("CloseAsync(Exception? error)", close);
        _body.AppendLine($"protected override void Clear() {{ {clear} }} }}");
        return route;
    }

    private void Lifecycle(string name, StringBuilder body)
    {
        if (body.ToString().Contains("await "))
        {
            _body.AppendLine(Pool(true));
            _body.AppendLine($"protected override async ValueTask {name} {{ {body} }}");
        }
        else
            _body.AppendLine($"protected override ValueTask {name} {{ {body} return default; }}");
    }
}
