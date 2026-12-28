using System.Collections.Generic;
using System.Linq;

namespace Zendiator.SourceGenerator;

internal sealed partial class Fusion
{
    private static bool CanSplit(Route route, Step[] hooks, Step? around, bool awaits) =>
        route.Family == Family.SendAsync && !route.Request.Multi && around == null && awaits &&
        hooks.All(s => s.After?.Awaits != true && s.Error?.Awaits != true && s.Finally?.Awaits != true &&
            !(s.Owned && s.Before!.AsyncDisposable));

    private void Split(Route route, Step[] hooks, string signature)
    {
        _split.Add(route.Index);
        var resumes = new List<(int At, string Declaration)>();
        string Pending(int at, string call, Callback? before = null)
        {
            var name = (before == null ? "AwaitH" : "AwaitB" + hooks[at].Index) + "_Route" + route.Index;
            var variable = before == null ? "handler" : "b" + hooks[at].Index;
            var result = before?.Result ?? route.Result;
            var task = before?.ReturnsTask == true ? "Task" : "ValueTask";
            var pending = result == "void" ? task : task + "<" + result + ">";
            var arguments = new List<string> { variable, "request", "token" };
            var parameters = new List<string> { pending + " pending", route.Request.Type + " request", "CT token" };
            _body.AppendLine($"var {variable} = {call};");
            _body.AppendLine($"if (!{variable}.IsCompletedSuccessfully) {{");
            for (var i = 0; i <= at && i < hooks.Length; i++)
            {
                var step = hooks[i];
                if (step.Finally != null || step.Owned)
                    _body.AppendLine($"handedOff{step.Index} = true;");
                if (!step.Stage.Service.Static)
                {
                    parameters.Add((step.Stage.Service.Boxed ? "object" : step.Stage.Service.Type) + " " + step.Variable);
                    arguments.Add(step.Variable);
                }
                if (step.Saved != null)
                {
                    parameters.Add(route.Request.Type + " " + step.Saved);
                    arguments.Add(step.Saved);
                }
                if (i < at && step.State)
                {
                    parameters.Add(step.Before!.Result + " " + step.Local);
                    arguments.Add(step.Local);
                }
            }
            _body.AppendLine($"return {name}({string.Join(", ", arguments)}); }}");
            resumes.Add((at, $"private async {route.Return} {name}({string.Join(", ", parameters)}) {{"));
            return variable + (result == "void" ? ".GetAwaiter().GetResult()" : ".Result");
        }

        void Finish(bool fast, bool resumeHandler)
        {
            var handler = route.Handlers[0];
            var expression = resumeHandler ? "pending" : Call(handler, Argument(route, handler), "token");
            var call = fast ? Pending(hooks.Length, expression) : $"await {expression}.ConfigureAwait(false)";
            _body.AppendLine((route.Void ? "" : "result = ") + call + ";");
            foreach (var step in hooks.Reverse())
            {
                if (step.After != null)
                    _body.AppendLine((step.After.Result == "void" ? "" : "result = ") + Invoke(route, step, step.After) + ";");
                Exit(route, step, fast);
            }
            if (fast)
                _body.AppendLine(route.Void ? "return default;" : "return new(result);");
            else if (!route.Void)
                _body.AppendLine("return result;");
            _body.AppendLine("}");
        }

        _body.AppendLine(signature + " {");
        Guard(route, false);
        _body.AppendLine("var cancellable = token.CanBeCanceled; if (cancellable) token.ThrowIfCancellationRequested();");
        if (!route.Void)
            _body.AppendLine($"{route.Result} result;");
        for (var i = 0; i < hooks.Length; i++)
        {
            var step = hooks[i];
            BeginStep(route, step, split: true);
            if (step.Before is { } before)
            {
                var call = Invoke(route, step, before, raw: true);
                ApplyBefore(route, step, before.Awaits ? Pending(i, call, before) : call, false, split: true);
            }
        }
        Finish(true, false);

        foreach (var resume in resumes)
        {
            _body.AppendLine("[MethodImpl(MethodImplOptions.NoInlining)]");
            _body.AppendLine(Pool(route.Void));
            _body.AppendLine(resume.Declaration);
            if (!route.Void)
                _body.AppendLine($"{route.Result} result;");
            for (var i = 0; i < hooks.Length; i++)
            {
                var step = hooks[i];
                if (i <= resume.At)
                {
                    BeginStep(route, step, resumed: true, acquired: i < resume.At);
                    if (i == resume.At)
                        ApplyBefore(route, step, "await pending.ConfigureAwait(false)", true);
                }
                else
                    Enter(route, step, true);
            }
            Finish(false, resume.At == hooks.Length);
        }
    }
}
