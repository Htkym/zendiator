using System;
using System.Linq;
using System.Text;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion
{
    private void Stream(Route route)
    {
        var handler = route.Handlers.Single();
        var name = "Cursor" + route.Index;
        var steps = route.Stages.Select((stage, i) => Bind(route, stage, i)).ToArray();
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
        string Resolve(Service service) => service.Static ? service.Type :
            Receiver(service).Replace("_sp", "Parent._sp").Replace("_slot", "Parent._slot")
                .Replace("_block", "Parent._block").Replace("_transients", "Parent._transients")
                .Replace("Get<", "Parent.Get<");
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
            if (step.Protected || step.After != null)
                open.AppendLine($"_entered = {step.Index + 1};");
            if (step.Before is not { } before)
                continue;
            var call = Invoke(route, step, before, token: "Token");
            if (before.Result == request)
                open.Append("Request = request = ");
            else if (before.Result != "void")
            {
                _body.AppendLine($"private {before.Result} {step.Local} = default!;");
                open.Append(step.Local + " = ");
                clear.AppendLine(step.Local + " = default!;");
            }
            open.AppendLine(call + ";");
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
            var call = Call(handler, "Request", "Token", Resolve(handler.Service)).Replace("(_sp.", "(Parent._sp.").Replace(", _sp.", ", Parent._sp.");
            open.AppendLine(handler.Cursor == null ? $"_source = {call}.GetAsyncEnumerator(Token);" : $"_source = await {call}.ConfigureAwait(false);");
            open.AppendLine("_opened = true;");
            clear.AppendLine("_opened = false; _source = default!;");
            close.AppendLine("if (_opened) await _source.DisposeAsync().ConfigureAwait(false);");
            _body.AppendLine($"private {item} IteratorCurrent => _source.Current;");
            _body.AppendLine("private ValueTask<bool> IteratorNextAsync() => _source.MoveNextAsync();");
        }
        if (transforms.Count == 0)
        {
            _body.AppendLine($"protected override {item} CurrentCore => IteratorCurrent;");
            _body.AppendLine("protected override ValueTask<bool> MoveNextCoreAsync() => IteratorNextAsync();");
        }
        else
        {
            if (handler.Iterator != null)
                _body.AppendLine("protected override bool WrapsItems => true;");
            _body.AppendLine($"private {output} _item = default!;");
            clear.AppendLine("_item = default!;");
            _body.AppendLine($"protected override {output} CurrentCore => _item;");
            _body.AppendLine(Pool(false));
            _body.AppendLine("protected override async ValueTask<bool> MoveNextCoreAsync() { var request = Request;");
            _body.AppendLine("while (await IteratorNextAsync().ConfigureAwait(false)) { var item = IteratorCurrent;");
            var current = "item";
            foreach (var step in transforms)
            {
                if (step.Filter != null)
                    _body.AppendLine($"if (!({Invoke(route, step, step.Filter, token: "Token", item: current)})) continue;");
                if (step.Map != null)
                {
                    var next = "item" + step.Index;
                    _body.AppendLine($"var {next} = {Invoke(route, step, step.Map, token: "Token", item: current)};");
                    current = next;
                    route = route with
                    {
                        Result = step.Map.Result
                    };
                }
            }
            _body.AppendLine($"_item = {current}; return true; }} return false; }}");
        }
        if (lifecycle.Length != 0)
        {
            close.Insert(0, "var request = Request; var original = error; try {\n");
            close.AppendLine("} catch (Exception cleanup) { error = cleanup; }");
            foreach (var step in lifecycle.AsEnumerable().Reverse())
            {
                close.AppendLine($"if (_entered > {step.Index}) {{ Exception? {step.Exception} = error; try {{");
                if (step.After != null)
                    close.AppendLine($"if (error == null) {Invoke(route, step, step.After, token: "Token")};");
                if (step.Error != null)
                    close.AppendLine($"if (error != null) {Invoke(route, step, step.Error, token: "Token")};");
                close.AppendLine($"}} catch (Exception replacement) {{ {step.Exception} = error = replacement; }}");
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
