using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Zendiator.CodeFixes.Tests;

public sealed partial class CodeFixTests
{
    private static async Task<ImmutableArray<Diagnostic>> MigrationDiagnostics(Project project) =>
        await (await project.GetCompilationAsync(Token))!.WithAnalyzers([new MediatRMigrationAnalyzer()]).GetAnalyzerDiagnosticsAsync(Token);

    private static Project WithoutMediatR(Project project) => project.WithMetadataReferences(project.MetadataReferences.Where(r =>
        Path.GetFileName(r.Display) is not ("MediatR.dll" or "MediatR.Contracts.dll")));

    [Fact]
    public async Task FixAllMigratesAHostAndRunsItWithoutMediatR()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "MediatRConsumer", """
            global using MediatR;
            global using System.Threading;
            global using System.Threading.Tasks;
            public sealed record Sum(int Left, int Right) : IRequest<int>;
            public sealed record Touch : IRequest;
            public sealed record Commit : IRequest<Unit>;
            public sealed record Notice(int Amount) : INotification;
            public sealed record Rows(int Count) : IStreamRequest<int>;
            """, """
            using System.Collections.Generic;
            using M = global::MediatR;
            public sealed partial class Receiver : M.IRequestHandler<Sum, int>, IRequestHandler<Touch>,
                global::MediatR.INotificationHandler<Notice>, IStreamRequestHandler<Rows, int>
            {
                public static int Total;
                public Task<int> Handle(Sum request, CancellationToken token) =>
                    Task.FromResult(request.Left + request.Right);
                public async Task Handle(Touch command, CancellationToken token)
                {
                    await Task.Yield();
                    Total += 10;
                }
                Task INotificationHandler<Notice>.Handle(Notice note, CancellationToken token)
                {
                    Total += note.Amount;
                    return Task.CompletedTask;
                }
                public async IAsyncEnumerable<int> Handle(Rows rows, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
                {
                    for (var i = 1; i <= rows.Count; ++i)
                    {
                        await Task.Yield();
                        token.ThrowIfCancellationRequested();
                        yield return i;
                    }
                }
                public Task<int> Handle(string other) => Task.FromResult(other.Length);
            }
            """, """
            public sealed partial class Receiver : IRequestHandler<Commit, Unit>
            {
                public Task<Unit> Handle(Commit request, CancellationToken token) => Unit.Task;
            }
            """, """
            public sealed class Audit : IPipelineBehavior<Sum, int>
            {
                public async Task<int> Handle(Sum input, RequestHandlerDelegate<int> proceed, CancellationToken ct)
                {
                    var value = await proceed().ConfigureAwait(false);
                    return value + 1;
                }
            }
            """, """
            using Microsoft.Extensions.DependencyInjection;
            public static class Host
            {
                private static Task<int> SumAsync(ISender sender) => sender.Send<int>(new Sum(2, 3));
                private static Task<object?> Boxed(ISender sender, object request, CancellationToken token) =>
                    sender.Send(cancellationToken: token, request: request);
                public static async Task<int> Run()
                {
                    var services = new ServiceCollection();
                    services.AddMediatR(c =>
                    {
                        c.RegisterServicesFromAssemblyContaining<Receiver>();
                        c.AddBehavior<Audit>();
                    });
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                    IPublisher events = mediator;
                    var result = await SumAsync(mediator);
                    result += (int)(await Boxed(mediator, new Sum(3, 5), default))!;
                    await mediator.Send(new Touch());
                    _ = await mediator.Send(new Commit());
                    await events.Publish<Notice>(notification: new Notice(14), cancellationToken: default);
                    await foreach (var row in mediator.CreateStream<int>(new Rows(2)))
                        result += row;
                    return result + Receiver.Total;
                }
            }
            """);
        var before = (await project.GetCompilationAsync(Token))!;
        Assert.Empty(before.GetDiagnostics(Token).Where(d => d.Severity == DiagnosticSeverity.Error));
        var diagnostics = await MigrationDiagnostics(project);
        Assert.Equal(project.DocumentIds.Count, diagnostics.Length);
        Assert.All(diagnostics, d =>
        {
            Assert.Equal("ZEN2003", d.Id);
            Assert.Equal(DiagnosticSeverity.Info, d.Severity);
        });
        var provider = new MediatRMigrationCodeFixProvider();
        var first = project.Documents.First();
        var tree = await first.GetSyntaxTreeAsync(Token);
        var action = Assert.Single(await Actions(first, diagnostics.Single(d => d.Location.SourceTree == tree), provider));
        Assert.Equal("Migrate MediatR to Zendiator", action.Title);
        var context = new FixAllContext(first, provider, FixAllScope.Project, action.EquivalenceKey,
            provider.FixableDiagnosticIds, new FixDiagnostics(diagnostics), Token);
        var fix = await provider.GetFixAllProvider().GetFixAsync(context);
        Assert.NotNull(fix);
        await Apply(workspace, fix);
        project = workspace.CurrentSolution.GetProject(project.Id)!;
        Assert.Empty(await MigrationDiagnostics(project));
        project = WithoutMediatR(project);
        await Compiles(project);
        using var output = new MemoryStream();
        var emitted = (await project.GetCompilationAsync(Token))!.Emit(output, cancellationToken: Token);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var run = Assembly.Load(output.ToArray()).GetType("Host")!.GetMethod("Run")!;
        Assert.Equal(42, await (Task<int>)run.Invoke(null, null)!);
    }

    [Fact]
    public async Task DirectActionRetainsOtherContractsAndConvertsExplicitGenericPipelinesAndTaskHelpers()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "MediatRContracts", """
            using System.Threading;
            using System.Threading.Tasks;
            using MediatR;
            public sealed record Read : IRequest<int>;
            public sealed class Handler : IRequestHandler<Read, int>
            {
                public Task<int> Handle(Read input, CancellationToken ct) => Fetch(ct);
                public Task<int> Fetch(CancellationToken ct) => Task.FromResult(42);
            }
            public sealed class Forward<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
            {
                Task<TResponse> IPipelineBehavior<TRequest, TResponse>.Handle(TRequest query, RequestHandlerDelegate<TResponse> next, CancellationToken token)
                    => next.Invoke(token);
            }
            namespace Other
            {
                public interface IRequest<T>;
                public sealed record Keep : IRequest<int>;
                public sealed class ISender
                {
                    public void Send(Keep request) { }
                    public void Run() => this.Send(new Keep());
                }
            }
            """);
        var action = Assert.Single(await Actions(project.Documents.Single(), Assert.Single(await MigrationDiagnostics(project)),
            new MediatRMigrationCodeFixProvider()));
        await Apply(workspace, action);
        var changed = WithoutMediatR(workspace.CurrentSolution.GetProject(project.Id)!);
        await Compiles(changed);
        var source = (await changed.Documents.Single().GetTextAsync(Token)).ToString();
        Assert.Contains("next.InvokeAsync(query, token)", source);
        Assert.Contains("record Keep : IRequest<int>", source);
        Assert.Contains("this.Send(new Keep())", source);
    }

    [Fact]
    public async Task ProjectsWithoutMediatRAndUnrelatedNamesDoNotOfferMigration()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "OtherLibrary", """
            namespace Other;
            public interface IRequest<T>;
            public sealed record Example : IRequest<int>;
            """);
        Assert.Empty(await MigrationDiagnostics(project));
        var without = WithoutMediatR(AddProject(workspace, "NoReference", """
            using MediatR;
            namespace MediatR { public interface IRequest<T>; }
            public sealed record Local : IRequest<int>;
            """));
        Assert.Empty(await MigrationDiagnostics(without));
    }
}
