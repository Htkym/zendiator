using Microsoft.CodeAnalysis;
using Xunit;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Theory]
    [InlineData("foreach (var item in new[] { 1, 2 }) yield return item;", "ForEachStatement")]
    [InlineData("while (true) { yield return 1; yield return 2; }", "one direct yield return")]
    public void Pooled_stream_requirement_turns_iterator_fallback_into_a_specific_error(string loop, string reason)
    {
        var source = Imports + $$"""
            public sealed record Rows : IStreamRequest<int>
            {
                [Handler(RequirePooledStream = true)]
                public static async System.Collections.Generic.IAsyncEnumerable<int> Read(Rows request)
                {
                    await Task.Yield();
                    {{loop}}
                }
            }
            """ + Configure();
        var compilation = SyncCompilation(source, "Pooling");
        var driver = SyncDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var error = Assert.Single(driver.GetRunResult().Diagnostics, d => d.Id == "ZEN2020");
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Rows.Read", error.GetMessage());
        Assert.Contains(reason, error.GetMessage());
        var fallback = Compile(SyncCompilation(source.Replace("RequirePooledStream = true", "RequirePooledStream = false"), "Fallback"));
        Assert.Contains(Sources(fallback), s => s.Contains(".GetAsyncEnumerator(Token)"));
    }

    [Fact]
    public void An_implicit_awaiter_call_preserves_execution_context_isolation()
    {
        var source = Imports + """
            public sealed record Rows(Pause Wait) : IStreamRequest<int>
            {
                [Handler(RequirePooledStream = true)]
                public static async System.Collections.Generic.IAsyncEnumerable<int> Read(Rows request)
                {
                    for (var i = 0; i < 10; i++)
                    {
                        await request.Wait;
                        yield return i;
                    }
                }
            }
            public sealed class Pause
            {
                public System.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => Task.CompletedTask.GetAwaiter();
            }
            """ + Configure();
        var text = string.Join("\n", Sources(Compile(SyncCompilation(source, "ImplicitAwait"))));
        Assert.DoesNotContain("IsolatesExecutionContext => false", text);
    }

    [Theory]
    [InlineData("public int Map(Rows r, int item) => item * 2;", true, false)]
    [InlineData("public int Map(Rows r, int item) => r.Next(item);", false, false)]
    [InlineData("public async ValueTask<int> MapAsync(Rows r, int item) { await Task.Yield(); return item; }", false, true)]
    public void Cursor_elides_context_and_item_wrappers_only_for_safe_transforms(string transform, bool contextFree, bool wraps)
    {
        var source = Imports + $$"""
            [UseMiddleware<Scale>]
            public sealed record Rows(int Count) : IStreamRequest<int>
            {
                public int Next(int item) => item + 1;
                [Handler(RequirePooledStream = true)]
                public static async System.Collections.Generic.IAsyncEnumerable<int> Read(Rows request)
                {
                    var i = 0;
                    while (i < request.Count)
                    {
                        if (i == 10) yield break;
                        await Task.Yield();
                        yield return i++;
                    }
                }
            }
            [Middleware] public sealed class Scale { {{transform}} }
            """ + Configure();
        var text = string.Join("\n", Sources(Compile(SyncCompilation(source, "Transform"))));
        Assert.Equal(contextFree, text.Contains("IsolatesExecutionContext => false"));
        Assert.Equal(wraps, text.Contains("WrapsItems => true"));
        Assert.Equal(wraps, text.Contains("async ValueTask<bool> MoveNextCoreAsync()"));
        Assert.Equal(!wraps, text.Contains("override bool TryAcceptCurrent()"));
    }
}
