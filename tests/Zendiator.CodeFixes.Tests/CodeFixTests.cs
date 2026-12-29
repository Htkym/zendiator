using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using Zendiator.CodeFixes;
using Zendiator.SourceGenerator;

namespace Zendiator.CodeFixes.Tests;

public sealed partial class CodeFixTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)).ToArray();

    private static readonly CSharpParseOptions ParseOptions = new CSharpParseOptions(LanguageVersion.Preview)
        .WithFeatures([new("InterceptorsNamespaces", "Zendiator.Generated.Interceptors")]);

    private sealed class GeneratorReference : AnalyzerReference
    {
        private readonly ImmutableArray<ISourceGenerator> _generators = [new ZendiatorGenerator().AsSourceGenerator()];
        public override string FullPath => typeof(ZendiatorGenerator).Assembly.Location;
        public override object Id => typeof(GeneratorReference);
        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzers(string language) => [];
        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzersForAllLanguages() => [];
        public override ImmutableArray<ISourceGenerator> GetGenerators(string language) => _generators;
    }

    private static Project AddProject(AdhocWorkspace workspace, string name, params string[] sources)
    {
        var project = workspace.AddProject(name, LanguageNames.CSharp).WithMetadataReferences(References)
            .WithParseOptions(ParseOptions)
            .AddAnalyzerReference(new GeneratorReference())
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        for (int i = 0; i < sources.Length; i++)
        {
            var file = $"Source{i}.cs";
            project = project.AddDocument(file, SourceText.From(sources[i]), filePath: Path.Combine(name, file)).Project;
        }
        Assert.True(workspace.TryApplyChanges(project.Solution));
        return workspace.CurrentSolution.GetProject(project.Id)!;
    }

    private static async Task<ImmutableArray<Diagnostic>> Diagnostics(Project project)
    {
        var compilation = (await project.GetCompilationAsync(Token))!;
        var calls = await compilation.WithAnalyzers([new CallSiteAnalyzer()]).GetAnalyzerDiagnosticsAsync(Token);
        return calls.AddRange((await MarkerDiagnostics(project)).Where(d => d.Id == "ZEN2002"));
    }

    private static async Task<List<CodeAction>> Actions(Document doc, Diagnostic diagnostic, CodeFixProvider provider)
    {
        var actions = new List<CodeAction>();
        await provider.RegisterCodeFixesAsync(new CodeFixContext(doc, diagnostic, (action, _) => actions.Add(action), Token));
        return actions;
    }

    private static async Task Apply(AdhocWorkspace workspace, CodeAction action)
    {
        var operation = Assert.Single((await action.GetOperationsAsync(Token)).OfType<ApplyChangesOperation>());
        Assert.True(workspace.TryApplyChanges(operation.ChangedSolution));
    }

    private static async Task Compiles(Project project)
    {
        var diagnostics = (await project.GetCompilationAsync(Token))!.GetDiagnostics(Token);
        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Diagnostics(project));
    }

    private sealed class FixDiagnostics(ImmutableArray<Diagnostic> diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
        {
            var tree = await document.GetSyntaxTreeAsync(cancellationToken);
            return diagnostics.Where(d => d.Location.SourceTree == tree);
        }

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult(Enumerable.Empty<Diagnostic>());

        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken)
        {
            var compilation = await project.GetCompilationAsync(cancellationToken);
            return diagnostics.Where(d => d.Location.SourceTree != null && compilation!.ContainsSyntaxTree(d.Location.SourceTree));
        }
    }

    [Fact]
    public void EditorCanDiscoverEachDiagnosticFix()
    {
        using var exports = new System.Composition.Hosting.ContainerConfiguration()
            .WithAssembly(typeof(MiddlewareCodeFixProvider).Assembly).CreateContainer();
        var ids = exports.GetExports<CodeFixProvider>().SelectMany(p => p.FixableDiagnosticIds).Order().ToArray();
        Assert.Equal(["ZEN0035", "ZEN2001", "ZEN2002", "ZEN2003", "ZEN2010", "ZEN2030"], ids);
    }

    [Fact]
    public async Task LostSubscriptionFixRetainsBothHandlesWithoutShadowingALaterVariable()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "Events", """
            public class Consumer
            {
                public int Listen(Zendiator.PubSub.ISubscriber<int> events)
                {
                    events.Subscribe(n => { });
                    events.SubscribeAsync((n, ct) => default);
                    int subscription = events.SubscriberCount;
                    return subscription;
                }
            }
            """);
        for (int i = 2; i > 0; --i)
        {
            var diagnostics = await Diagnostics(project);
            Assert.Equal(i, diagnostics.Length);
            var diagnostic = diagnostics[0];
            Assert.Equal("ZEN2030", diagnostic.Id);
            var action = Assert.Single(await Actions(project.Documents.Single(), diagnostic, new RouteCodeFixProvider()));
            await Apply(workspace, action);
            project = workspace.CurrentSolution.GetProject(project.Id)!;
        }
        await Compiles(project);
        Assert.Equal(2, (await project.Documents.Single().GetTextAsync(Token)).ToString().Split("using var ").Length - 1);
    }

#if NET11_0_OR_GREATER
    [Theory]
    [InlineData("Rejected?")]
    [InlineData("UnionOutcome<Rejected>")]
    public async Task ShortCircuitFixAddsTheExactCaseToALocalResponseUnion(string outcome)
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "Orders", $$"""
            using Zendiator;
            namespace Shop;
            public record Rejected;
            public record Request : ISyncRequest<Reply>
            {
                [Handler] public static Reply Handle(Request request) => default;
            }
            [Middleware] public class Guard
            {
                public static {{outcome}} Before(Request request) => default;
            }
            public static class Startup
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    services.AddZendiator(c => c.UseMiddleware<Guard>());
            }
            """, "namespace Shop; public union Reply(int, string);");
        var diagnostic = Assert.Single(await MarkerDiagnostics(project));
        Assert.Equal("ZEN2010", diagnostic.Id);
        var provider = new RouteCodeFixProvider();
        var action = Assert.Single(await Actions(project.Documents.First(), diagnostic, provider));
        await Apply(workspace, action);
        var updated = workspace.CurrentSolution.GetProject(project.Id)!;
        Assert.Contains("Reply(int, string, global::Shop.Rejected)", (await updated.Documents.Last().GetTextAsync(Token)).ToString());
        Assert.Empty(await MarkerDiagnostics(updated));
        Assert.Empty(await Actions(updated.Documents.First(), diagnostic, provider));
        await Compiles(updated);
    }
#endif

    [Fact]
    public async Task OnlyMissingTypedRoutesOnGeneratedReceiversAreReported()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "Routes", """
            using Zendiator;
            using System.Threading;
            using System.Threading.Tasks;
            public record Existing : IRequest<int>;
            public record Missing : IRequest<int>;
            public readonly record struct SyncMissing : ISyncRequest<string>;
            public record Known : INotification;
            public record Unknown : Known;
            [System.CodeDom.Compiler.GeneratedCode("Zendiator", "2.0.0")]
            public interface IZendiator
            {
                ValueTask<int> SendAsync(Existing request, CancellationToken token = default);
                void Publish(in Known notification);
                void Publish<T>(in T notification) where T : INotification;
            }
            public interface Mediator { }
            public class Client
            {
                public void Run(Mediator other, IZendiator mediator, IRequest<int> dynamicRequest)
                {
                    other.SendAsync(new Missing());
                    mediator.SendAsync(new Existing());
                    mediator.SendAsync(new Existing(), "wrong token");
                    mediator.SendAsync(dynamicRequest);
                    mediator.SendAsync(new object());
                    mediator.SendAsync(token: default, request: new Missing());
                    mediator?.Send(new SyncMissing());
                    mediator.Publish<Known>(new Known());
                    mediator.Publish<Unknown>(new Unknown());
                }
            }
            """);
        var diagnostics = await Diagnostics(project);
        Assert.Equal(3, diagnostics.Length);
        Assert.All(diagnostics, d => Assert.Equal("ZEN2001", d.Id));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Unknown'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'Missing'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.GetMessage().Contains("'SyncMissing'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SolutionFixAllConvertsHooksAndWrappersWithoutTouchingOtherLibraries()
    {
        using var workspace = new AdhocWorkspace();
        var one = AddProject(workspace, "Orders", """
            using System;
            using System.Threading;
            using Zendiator;
            public record Request(int Value) : IRequest<int>;
            [Handler]
            public sealed class Read : IRequestHandler<Request, int>
            {
                public System.Threading.Tasks.ValueTask<int> HandleAsync(Request request, CancellationToken token) => new(request.Value);
            }
            public static class App
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    services.AddZendiator(c => { c.UseMiddleware<Audit>(); c.UseMiddleware<Wrapper>(); });
            }
            public sealed class Audit : ISendRequestTransform<Request>, ISendExceptionObserver<Request>, IDisposable
            {
                public Request Before(Request request, CancellationToken token) => request;
                void ISendExceptionObserver<Request>.OnException(Request request, Exception error, CancellationToken token) => throw error;
                public void Dispose() { }
            }
            """, """
            using Z = Zendiator;
            using System.Threading;
            using System.Threading.Tasks;
            public sealed class Wrapper : Z.IAsyncSendWrapper<Request, int>
            {
                public ValueTask<int> InvokeAsync<T>(Request request, T next, CancellationToken token)
                    where T : Z.IAsyncSendContinuation<Request, int> => next.InvokeAsync(request, token);
            }
            namespace Other
            {
                public interface ISendWrapper<T, TResult> { }
                public sealed class Keep : ISendWrapper<Request, int> { }
            }
            """);
        var two = AddProject(workspace, "Warehouse", """
            using Zendiator;
            using System.Threading;
            using System.Threading.Tasks;
            public record Message : IRequest;
            public record Write : ISyncRequest;
            [Handler]
            public sealed class Handler : IRequestHandler<Message>, ISyncRequestHandler<Write>
            {
                public ValueTask HandleAsync(Message request, CancellationToken token) => default;
                public void Handle(Write request, CancellationToken token) { }
            }
            public static class App
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    services.AddZendiator(c =>
                    {
                        c.UseMiddleware<Gate>(when: static r => r.IsAssignableTo<Message>());
                        c.UseMiddleware<Retry>(when: static r => r.IsAssignableTo<Message>());
                        c.UseMiddleware<Sync>(when: static r => r.IsAssignableTo<Write>());
                    });
            }
            public sealed class Gate : IAsyncSendWrapper<Message>
            {
                public ValueTask InvokeAsync<T>(Message request, T next, CancellationToken token)
                    where T : IAsyncSendContinuation<Message> => token.IsCancellationRequested ? ValueTask.CompletedTask : next.InvokeAsync(request, token);
            }
            public sealed class Retry : IPipelineBehavior<Message>
            {
                public async ValueTask HandleAsync<TNext>(Message request, TNext next, CancellationToken token)
                    where TNext : struct, IRequestContinuation<Message>
                {
                    if (token.IsCancellationRequested) return;
                    await next.InvokeAsync(request, token);
                }
            }
            public sealed class Sync : global::Zendiator.ISendWrapper<Write>
            {
                public void Invoke<TNext>(Write request, TNext next, CancellationToken token)
                    where TNext : ISendContinuation<Write> => next.Invoke(request, token);
            }
            """);
        one = workspace.CurrentSolution.GetProject(one.Id)!;
        var diagnostics = (await Diagnostics(one)).AddRange(await Diagnostics(two));
        Assert.Equal(5, diagnostics.Length);
        var provider = new MiddlewareCodeFixProvider();
        var first = one.Documents.First();
        var tree = await first.GetSyntaxTreeAsync(Token);
        var diagnostic = Assert.Single(diagnostics, d => d.Location.SourceTree == tree);
        var single = Assert.Single(await Actions(first, diagnostic, provider));
        var context = new FixAllContext(first, provider, FixAllScope.Solution, single.EquivalenceKey, provider.FixableDiagnosticIds,
            new FixDiagnostics(diagnostics), Token);
        var fixAll = await provider.GetFixAllProvider().GetFixAsync(context);
        Assert.NotNull(fixAll);
        await Apply(workspace, fixAll);
        foreach (var project in workspace.CurrentSolution.Projects)
        {
            await Compiles(project);
            Assert.Empty(await MarkerDiagnostics(project));
        }
        var text = (await workspace.CurrentSolution.GetDocument(first.Id)!.GetTextAsync(Token)).ToString();
        Assert.Contains("public void OnError(", text);
        Assert.Contains("global::Zendiator.MiddlewareAttribute", text);
    }
}
