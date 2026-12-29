using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Zendiator.SourceGenerator;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Zendiator.CodeFixes.Tests;

public sealed partial class CodeFixTests
{
    private const string Registration = """
        using Zendiator;
        using Microsoft.Extensions.DependencyInjection;
        namespace Shop;
        [ZendiatorComposition]
        public sealed class Orders;
        public static class Startup
        {
            public static void Add(IServiceCollection services) =>
                services.AddZendiator<Orders>(c => c.AddHandler<PriceHandler>());
        }
        """;

    private const string Price = """
        using System.Threading;
        using System.Threading.Tasks;
        using Zendiator;
        namespace Shop;
        public sealed record Price : IRequest<int>;
        [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
        public sealed class PriceHandler : IRequestHandler<Price, int>
        {
            public ValueTask<int> HandleAsync(Price request, CancellationToken token) => new(42);
        }
        """;

    private const string Missing = """
        using Zendiator;
        namespace Shop;
        public sealed record Lookup : IQuery<string?>;
        public static class Client
        {
            public static void Read(Generated.Orders.IZendiator mediator) => mediator.SendAsync(new Lookup());
        }
        """;

    private static async Task<ImmutableArray<Diagnostic>> MarkerDiagnostics(Project project)
    {
        var input = await project.WithAnalyzerReferences([]).GetCompilationAsync(Token);
        CSharpGeneratorDriver.Create([new ZendiatorGenerator().AsSourceGenerator()], parseOptions: ParseOptions)
            .RunGeneratorsAndUpdateCompilation(input!, out _, out var diagnostics, Token);
        return diagnostics;
    }

    [Fact]
    public async Task MarkingAnExplicitHandlerPreservesAttributesAndDoesNotReplayStaleEdits()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "Orders", Registration, Price);
        var doc = project.Documents.First();
        var diagnostic = Assert.Single(await MarkerDiagnostics(project));
        var provider = new MissingHandlerAttributeCodeFixProvider();
        var action = Assert.Single(await Actions(doc, diagnostic, provider));
        await Apply(workspace, action);
        var fixedProject = workspace.CurrentSolution.GetProject(project.Id)!;
        var updated = (await fixedProject.Documents.Last().GetTextAsync(Token)).ToString();
        Assert.Equal(Price.Replace("\r\n", "\n").Replace("[System.Diagnostics", "[global::Zendiator.HandlerAttribute]\n[System.Diagnostics"), updated.Replace("\r\n", "\n"));
        Assert.Empty(await Actions(fixedProject.Documents.First(), diagnostic, provider));
        await Compiles(fixedProject);
        Assert.Empty(await MarkerDiagnostics(fixedProject));
        await Apply(workspace, action);
        Assert.Equal(updated, (await workspace.CurrentSolution.GetProject(project.Id)!.Documents.Last().GetTextAsync(Token)).ToString());
    }

    [Fact]
    public async Task MarkerFixSkipsInvalidLinkedOrChangedHandlers()
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "Orders", Registration, Price);
        var diagnostic = Assert.Single(await MarkerDiagnostics(project));
        var provider = new MissingHandlerAttributeCodeFixProvider();
        var action = Assert.Single(await Actions(project.Documents.First(), diagnostic, provider));
        var handler = project.Documents.Last();
        var invalid = Price.Replace("ValueTask<int>", "int");
        Assert.True(workspace.TryApplyChanges(handler.WithText(SourceText.From(invalid)).Project.Solution));
        await Apply(workspace, action);
        Assert.Equal(invalid, (await workspace.CurrentSolution.GetDocument(handler.Id)!.GetTextAsync(Token)).ToString());
        Assert.Empty(await Actions(workspace.CurrentSolution.GetDocument(project.Documents.First().Id)!, diagnostic, provider));
        var linked = workspace.CurrentSolution.WithDocumentText(handler.Id, SourceText.From(Price))
            .AddDocument(DocumentId.CreateNewId(project.Id), "Linked.cs", SourceText.From(""), filePath: handler.FilePath);
        Assert.True(workspace.TryApplyChanges(linked));
        Assert.Empty(await Actions(workspace.CurrentSolution.GetDocument(project.Documents.First().Id)!, diagnostic, provider));
    }

    [Fact]
    public async Task DocumentFixAllAppliesEachMarkerOnce()
    {
        using var workspace = new AdhocWorkspace();
        var source = Registration.Replace("using Zendiator;", "using Zendiator; using System.Threading; using System.Threading.Tasks;")
            .Replace("c => c.AddHandler<PriceHandler>()", "c => { c.AddHandler<PriceHandler>(); c.AddHandler<TaxHandler>(); }");
        var declarations = Price[Price.IndexOf("public sealed record", StringComparison.Ordinal)..];
        var project = AddProject(workspace, "Orders", source + "\n" + declarations + "\n" + declarations.Replace("Price", "Tax"));
        var diagnostics = await MarkerDiagnostics(project);
        Assert.Equal(2, diagnostics.Length);
        var doc = project.Documents.Single();
        var provider = new MissingHandlerAttributeCodeFixProvider();
        var context = new FixAllContext(doc, provider, FixAllScope.Document, "Zendiator.AddHandlerAttribute", provider.FixableDiagnosticIds,
            new FixDiagnostics(diagnostics.Add(diagnostics[0])), Token);
        var action = await provider.GetFixAllProvider().GetFixAsync(context);
        Assert.NotNull(action);
        await Apply(workspace, action);
        var updated = workspace.CurrentSolution.GetDocument(doc.Id)!;
        Assert.Equal(2, (await updated.GetTextAsync(Token)).ToString().Split("[global::Zendiator.HandlerAttribute]").Length - 1);
        await Compiles(updated.Project);
        Assert.Empty(await MarkerDiagnostics(updated.Project));
    }

    [Theory]
    [InlineData(FixAllScope.Project)]
    [InlineData(FixAllScope.Solution)]
    public async Task MarkerFixAllUpdatesSeparateDeclarationsWithinScope(FixAllScope scope)
    {
        using var workspace = new AdhocWorkspace();
        var first = AddProject(workspace, "One", Registration, Price);
        var second = AddProject(workspace, "Two", Registration, Price);
        first = workspace.CurrentSolution.GetProject(first.Id)!;
        var diagnostics = (await MarkerDiagnostics(first)).AddRange(await MarkerDiagnostics(second));
        Assert.Equal(2, diagnostics.Length);
        await FixHandlers(workspace, first.Documents.First(), diagnostics, new MissingHandlerAttributeCodeFixProvider(), scope);
        var updated = workspace.CurrentSolution.GetProject(first.Id)!;
        await Compiles(updated);
        Assert.Empty(await MarkerDiagnostics(updated));
        second = workspace.CurrentSolution.GetProject(second.Id)!;
        if (scope == FixAllScope.Solution)
        {
            await Compiles(second);
            Assert.Empty(await MarkerDiagnostics(second));
        }
        else
            Assert.Equal("ZEN0035", Assert.Single(await MarkerDiagnostics(second)).Id);
    }

    private static async Task FixHandlers(AdhocWorkspace workspace, Document document, ImmutableArray<Diagnostic> diagnostics,
        CodeFixProvider provider, FixAllScope scope)
    {
        var tree = await document.GetSyntaxTreeAsync(Token);
        var diagnostic = diagnostics.First(d => d.Location.SourceTree == tree);
        var action = Assert.Single(await Actions(document, diagnostic, provider));
        var context = new FixAllContext(document, provider, scope, action.EquivalenceKey, provider.FixableDiagnosticIds,
            new FixDiagnostics(diagnostics), Token);
        var fix = Assert.IsAssignableFrom<FixAllProvider>(provider.GetFixAllProvider());
        Assert.Contains(scope, fix.GetSupportedFixAllScopes());
        await Apply(workspace, Assert.IsAssignableFrom<Microsoft.CodeAnalysis.CodeActions.CodeAction>(await fix.GetFixAsync(context)));
    }

    [Theory]
    [InlineData(FixAllScope.Document)]
    [InlineData(FixAllScope.Project)]
    [InlineData(FixAllScope.Solution)]
    public async Task MissingHandlerFixAllMergesRegistrationsAndDeduplicatesRequests(FixAllScope scope)
    {
        using var workspace = new AdhocWorkspace();
        var startup = Registration.Replace("c.AddHandler<PriceHandler>()", "c.AddModule<Billing>()") + """

            [ZendiatorModule]
            public class Billing
            {
                public static void Configure(ZendiatorConfiguration c) => c.AddModule<Taxes>();
            }
            """;
        var modules = """
            using Zendiator;
            namespace Shop;
            [ZendiatorModule]
            public class Taxes
            {
                public static void Configure(ZendiatorConfiguration c) => c.AddHandler<PriceHandler>();
            }
            """;
        var requests = Missing.Replace("public static class Client", "public record Extra : IRequest; public static class Client")
            .Replace("=> mediator.SendAsync(new Lookup());", "{ mediator.SendAsync(new Lookup()); mediator.SendAsync(new Extra()); }");
        var handlers = Price.Replace("public sealed class", "[Handler] public sealed class");
        var one = AddProject(workspace, "One", startup, handlers, modules, requests, Missing.Replace("Lookup", "Other").Replace("Client", "Third"));
        var two = AddProject(workspace, "Two", startup, handlers, modules, requests);
        one = workspace.CurrentSolution.GetProject(one.Id)!;
        var diagnostics = (await Diagnostics(one)).AddRange(await Diagnostics(two));
        Assert.Equal(5, diagnostics.Length);
        await FixHandlers(workspace, one.Documents.ElementAt(3), diagnostics.Add(diagnostics[0]), new GenerateHandlerCodeFixProvider(), scope);
        one = workspace.CurrentSolution.GetProject(one.Id)!;
        var registration = (await one.Documents.First().GetTextAsync(Token)).ToString();
        Assert.Equal(1, registration.Split("AddHandler<global::Shop.LookupHandler>()").Length - 1);
        Assert.Contains("AddHandler<global::Shop.ExtraHandler>()", registration);
        Assert.Equal(modules, (await one.Documents.ElementAt(2).GetTextAsync(Token)).ToString());
        if (scope == FixAllScope.Document)
            Assert.Contains("Other", Assert.Single(await Diagnostics(one)).GetMessage());
        else
            await Compiles(one);
        Assert.Empty(await MarkerDiagnostics(one));
        two = workspace.CurrentSolution.GetProject(two.Id)!;
        if (scope == FixAllScope.Solution)
        {
            await Compiles(two);
            Assert.Empty(await MarkerDiagnostics(two));
        }
        else
            Assert.Equal(2, (await Diagnostics(two)).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MatchingStaticMethodIsReusedWithoutCreatingASecondHandler(bool explicitSelection)
    {
        using var workspace = new AdhocWorkspace();
        var startup = explicitSelection ? Registration : Registration.Replace("c => c.AddHandler<PriceHandler>()", "");
        var marker = explicitSelection ? "[Handler]" : "";
        var request = Missing.Replace("public sealed record Lookup : IQuery<string?>;", $$"""
            public sealed record Lookup : IQuery<string?>
            {
                {{marker}} public static System.Threading.Tasks.ValueTask<string?> HandleAsync(Lookup query, System.Threading.CancellationToken ct) => default;
            }
            """);
        var project = AddProject(workspace, "Static", startup, Price.Replace("public sealed class", "[Handler] public sealed class"), request);
        var diagnostic = Assert.Single(await Diagnostics(project));
        var action = Assert.Single(await Actions(project.Documents.Last(), diagnostic, new GenerateHandlerCodeFixProvider()));
        await Apply(workspace, action);
        var updated = workspace.CurrentSolution.GetProject(project.Id)!;
        Assert.Equal(project.DocumentIds.Count, updated.DocumentIds.Count);
        if (explicitSelection)
            Assert.Contains("ScanHandlers<global::Shop.Lookup>()", (await updated.Documents.First().GetTextAsync(Token)).ToString());
        else
            Assert.Contains("[global::Zendiator.HandlerAttribute]", (await updated.Documents.Last().GetTextAsync(Token)).ToString());
        await Compiles(updated);
        Assert.Empty(await MarkerDiagnostics(updated));
    }

    [Fact]
    public async Task StaticHandlerFixDoesNotExposeAnUnselectedRoute()
    {
        using var workspace = new AdhocWorkspace();
        var request = Missing + """

            public static class Routes
            {
                [Handler] public static System.Threading.Tasks.ValueTask<string?> Read(Lookup lookup) => default;
                [Handler] public static void Delete(Restricted restricted) { }
            }
            public record Restricted : ISyncRequest;
            """;
        var project = AddProject(workspace, "Restricted", Registration, Price.Replace("public sealed class", "[Handler] public sealed class"), request);
        var diagnostic = Assert.Single(await Diagnostics(project));
        Assert.Empty(await Actions(project.Documents.Last(), diagnostic, new GenerateHandlerCodeFixProvider()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FixAllCannotExposeAnotherCompositionsNewHandlers(bool restrictedMethod)
    {
        using var workspace = new AdhocWorkspace();
        var restricted = restrictedMethod ? "public static ValueTask<int> HandleAsync(Restricted message) => new(2);" : "";
        var source = $$"""
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Zendiator;
            namespace Shop;
            [ZendiatorComposition] public class A;
            [ZendiatorComposition] public class B;
            public record Public : IRequest<int>;
            public record Restricted : IRequest<int>;
            public static class Routes
            {
                public static ValueTask<int> HandleAsync(Public message) => new(1);
                {{restricted}}

                public static void Add(IServiceCollection services)
                {
                    services.AddZendiator<A>(c => c.AddHandler<PriceHandler>());
                    services.AddZendiator<B>(c => c.AddHandler<PriceHandler>());
                }

                public static void Run(Generated.A.IZendiator a, Generated.B.IZendiator b)
                {
                    a.SendAsync(new Public());
                    b.SendAsync(new Restricted());
                }
            }
            """;
        var project = AddProject(workspace, "Isolation", source, Price.Replace("public sealed class", "[Handler] public sealed class"));
        var diagnostics = await Diagnostics(project);
        Assert.Equal(2, diagnostics.Length);
        var provider = new GenerateHandlerCodeFixProvider();
        var document = project.Documents.First();
        var single = Assert.Single(await Actions(document, diagnostics[0], provider));
        var context = new FixAllContext(document, provider, FixAllScope.Project, single.EquivalenceKey, provider.FixableDiagnosticIds,
            new FixDiagnostics(diagnostics), Token);
        var fix = await provider.GetFixAllProvider().GetFixAsync(context);
        if (fix != null)
            await Apply(workspace, fix);
        var updated = workspace.CurrentSolution.GetProject(project.Id)!;
        var compilation = (await updated.GetCompilationAsync(Token))!;
        IEnumerable<string> Routes(string marker) => compilation.GetTypeByMetadataName($"Shop.Generated.{marker}.IZendiator")!
            .GetMembers("SendAsync").OfType<IMethodSymbol>().Select(m => m.Parameters[0].Type.Name);
        Assert.DoesNotContain("Restricted", Routes("A"));
        Assert.DoesNotContain("Public", Routes("B"));
        if (!restrictedMethod)
            Assert.Contains("Restricted", Routes("B"));
    }

    [Fact]
    public async Task ExplicitRegistrationDoesNotAddASkeletonToAnExistingScan()
    {
        using var workspace = new AdhocWorkspace();
        var startup = Registration + """

            [ZendiatorComposition] public class Other;
            public static class Scan
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<Other>();
                public static void Add2(IServiceCollection services) => services.AddZendiator<Other>();
            }
            """;
        var project = AddProject(workspace, "Scan", startup, Price.Replace("public sealed class", "[Handler] public sealed class"), Missing);
        var diagnostic = Assert.Single(await Diagnostics(project));
        Assert.Empty(await Actions(project.Documents.Last(), diagnostic, new GenerateHandlerCodeFixProvider()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingHandlerFixCreatesANullableSkeletonAndRegistersItOnlyForExplicitSelection(bool scan)
    {
        using var workspace = new AdhocWorkspace();
        var startup = scan ? Registration.Replace("c.AddHandler<PriceHandler>()", "c.ScanHandlers<Orders>()") : Registration;
        var project = AddProject(workspace, "Orders", startup, Price.Replace("public sealed class", "[Handler] public sealed class"), Missing);
        var diagnostic = Assert.Single(await Diagnostics(project));
        var callSite = project.Solution.GetDocument(diagnostic.Location.SourceTree!)!;
        var action = Assert.Single(await Actions(callSite, diagnostic, new GenerateHandlerCodeFixProvider()));
        await Apply(workspace, action);
        var updated = workspace.CurrentSolution.GetProject(project.Id)!;
        var skeleton = updated.Documents.Single(d => d.Name == "LookupHandler.cs");
        var code = (await skeleton.GetTextAsync(Token)).ToString();
        Assert.Contains("IRequestHandler<global::Shop.Lookup, string?>", code);
        Assert.Contains("throw new global::System.NotImplementedException()", code);
        var registration = (await updated.Documents.First().GetTextAsync(Token)).ToString();
        Assert.Equal(!scan, registration.Contains("AddHandler<global::Shop.LookupHandler>()", StringComparison.Ordinal));
        await Compiles(updated);
        Assert.Empty(await MarkerDiagnostics(updated));
    }

    [Theory]
    [InlineData("ISyncRequest", "Send")]
    [InlineData("ISyncRequest<string>", "Send")]
    [InlineData("IRequest", "SendAsync")]
    [InlineData("IStreamRequest<int>", "StreamAsync")]
    public async Task FirstRouteCanBeGeneratedForAnEmptyDefaultComposition(string contract, string method)
    {
        using var workspace = new AdhocWorkspace();
        var project = AddProject(workspace, "First", $$"""
            using Zendiator;
            using Microsoft.Extensions.DependencyInjection;
            public readonly record struct Request : {{contract}};
            public static class Client
            {
                public static void Add(IServiceCollection services) => services.AddZendiator();
                public static void Run(IZendiator mediator) => mediator.{{method}}(new Request());
            }
            """);
        var diagnostic = Assert.Single(await Diagnostics(project));
        var action = Assert.Single(await Actions(project.Documents.Single(), diagnostic, new GenerateHandlerCodeFixProvider()));
        await Apply(workspace, action);
        var updated = workspace.CurrentSolution.GetProject(project.Id)!;
        await Compiles(updated);
        Assert.Empty(await MarkerDiagnostics(updated));
    }

    [Fact]
    public async Task ExplicitSelectionReusesAnExistingHandler()
    {
        using var workspace = new AdhocWorkspace();
        var startup = Registration.Replace("c.AddHandler<PriceHandler>()", "c.AddHandler<TaxHandler>()");
        var declarations = Price[Price.IndexOf("public sealed record", StringComparison.Ordinal)..];
        var handlers = (Price + "\n" + declarations.Replace("Price", "Tax")).Replace("public sealed class", "[Handler] public sealed class");
        var client = Missing.Replace("new Lookup()", "new Price()");
        var project = AddProject(workspace, "Orders", startup, handlers, client);
        var diagnostic = Assert.Single(await Diagnostics(project));
        var action = Assert.Single(await Actions(project.Solution.GetDocument(diagnostic.Location.SourceTree!)!, diagnostic, new GenerateHandlerCodeFixProvider()));
        await Apply(workspace, action);
        var updated = workspace.CurrentSolution.GetProject(project.Id)!;
        Assert.Equal(project.DocumentIds.Count, updated.DocumentIds.Count);
        Assert.Contains("AddHandler<global::Shop.PriceHandler>()", (await updated.Documents.First().GetTextAsync(Token)).ToString());
        await Compiles(updated);
        Assert.Empty(await MarkerDiagnostics(updated));
    }
}
