using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Xunit;

namespace Zendiator.CodeFixes.Tests;

public sealed partial class CodeFixTests
{
    [Fact]
    public async Task MigrationKeepsExplicitDispatchAndConvertsForwardingStreamMiddleware()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "Migrated", """
            using Microsoft.Extensions.DependencyInjection;
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using Z = global::Zendiator;
            using Zendiator.DependencyInjection;

            public record Query : Z.IRequest<int>;
            public record Numbers : Z.IStreamRequest<int>;

            [Z.Handler]
            public class Handler : Z.IRequestHandler<Query, int>, Z.IStreamHandler<Numbers, int>
            {
                public ValueTask<int> HandleAsync(Query request, CancellationToken token) => new(40);
                public async IAsyncEnumerable<int> Handle(Numbers request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
                {
                    await Task.Yield();
                    yield return 2;
                }
            }

            public class Cache : Z.IAsyncSendWrapper<Query, int>
            {
                public ValueTask<int> InvokeAsync<T>(Query request, T next, CancellationToken token) => new(-1);
                ValueTask<int> global::Zendiator.IAsyncSendWrapper<Query, int>.InvokeAsync<T>(Query request, T next, CancellationToken token) =>
                    Forward(request, next, token);

                private static ValueTask<int> Forward<T>(Query request, T next, CancellationToken token)
                    where T : Z.IAsyncSendContinuation<Query, int> => next.InvokeAsync(request, token);
            }

            public sealed class Validate : Z.IStructStreamMiddleware<Numbers, int>
            {
                public static int Opens;
                public ValueTask<IAsyncEnumerator<int>> OpenAsync<T>(Numbers request, T next, CancellationToken token)
                    where T : struct, Z.IStreamUpstream<Numbers, int>
                {
                    Opens++;
                    return next.OpenAsync(request, token);
                }
            }

            public static class Host
            {
                public static async Task<int> Run()
                {
                    var services = new ServiceCollection();
                    services.AddZendiator(c => { c.UseMiddleware<Cache>(); c.UseMiddleware<Validate>(); });
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var mediator = scope.ServiceProvider.GetRequiredService<Z.IZendiator>();
                    var result = await mediator.SendAsync(new Query());
                    await foreach (var item in mediator.StreamAsync(new Numbers()))
                        result += item;
                    return Validate.Opens == 1 ? result : 0;
                }
            }
            """, """
            using Zendiator;
            using global::Zendiator.DependencyInjection;
            using Old = Zendiator.DependencyInjection;
            public class Config { public Old.ZendiatorConfiguration Settings { get; } = new(); }
            """);
        var diagnostics = await Diagnostics(project);
        var provider = new MiddlewareCodeFixProvider();
        var context = new FixAllContext(project.Documents.First(), provider, FixAllScope.Solution, "Zendiator.ConvertMiddleware",
            provider.FixableDiagnosticIds, new FixDiagnostics(diagnostics), Token);
        var action = await provider.GetFixAllProvider().GetFixAsync(context);
        Assert.NotNull(action);
        await Apply(workspace, action);
        project = workspace.CurrentSolution.GetProject(project.Id)!;
        await Compiles(project);
        Assert.Empty(await MarkerDiagnostics(project));
        using var assembly = new MemoryStream();
        var emit = (await project.GetCompilationAsync(Token))!.Emit(assembly, cancellationToken: Token);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        var run = Assembly.Load(assembly.ToArray()).GetType("Host")!.GetMethod("Run")!;
        Assert.Equal(42, await (Task<int>)run.Invoke(null, null)!);
    }

    [Fact]
    public async Task MigrationLeavesCustomStreamOwnershipAndUnrelatedNamespacesAlone()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "Custom", """
            using Zendiator;
            using Zendiator.DependencyInjection;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            namespace Zendiator.DependencyInjection { public class CustomRegistration; }
            public class Custom : IStreamMiddleware<int, int>
            {
                public ValueTask<IAsyncEnumerator<int>> OpenAsync(int request, IStreamUpstream<int, int> next, CancellationToken token)
                    => next.OpenAsync(request + 1, token);
            }
            public class ReplaceToken : IStreamMiddleware<int, int>
            {
                public ValueTask<IAsyncEnumerator<int>> OpenAsync(int request, IStreamUpstream<int, int> next, CancellationToken token)
                {
                    token = default;
                    return next.OpenAsync(request, token);
                }
            }
            """);
        Assert.Empty(await Diagnostics(project));
    }
}
