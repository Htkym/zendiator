using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Zendiator.SourceGenerator;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    private static readonly CSharpParseOptions SyncParseOptions = new CSharpParseOptions(LanguageVersion.CSharp15)
        .WithFeatures(new[] { new KeyValuePair<string, string>("InterceptorsNamespaces", "Zendiator.Generated.Interceptors") });
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Select(p => MetadataReference.CreateFromFile(p)).ToArray();
    private static CSharpCompilation SyncCompilation(string source, string assemblyName) => CSharpCompilation.Create(assemblyName,
        [CSharpSyntaxTree.ParseText(source, SyncParseOptions, "App.cs")], References,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    private static GeneratorDriver SyncDriver() => CSharpGeneratorDriver.Create([new ZendiatorGenerator().AsSourceGenerator()],
        parseOptions: SyncParseOptions, driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, true));

    private const string Imports = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Zendiator;
        namespace App;

        """;

    private const string TypedRoute = """
        public readonly record struct Message(int Input) : IRequest<int>;
        [Handler]
        public sealed class Receiver : IRequestHandler<Message, int>
        {
            public ValueTask<int> HandleAsync(Message request, CancellationToken token) => new(request.Input);
        }

        """;

    private static string Configure(string registrations = "", bool named = true) => $$"""
        [ZendiatorComposition("module")]
        public sealed class Module;
        public static class Program
        {
            public static void Add(IServiceCollection services) =>
                services.AddZendiator{{(named ? "<Module>" : "")}}(c => { {{registrations}} });
        }
        """;

    private static GeneratorDriver Compile(CSharpCompilation source, GeneratorDriver? driver = null)
    {
        var updated = (driver ?? SyncDriver()).RunGeneratorsAndUpdateCompilation(source, out var result, out var diagnostics, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        using var bytes = new MemoryStream();
        var emitted = result.Emit(bytes, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        return updated;
    }

    private static string[] Sources(GeneratorDriver driver) =>
        driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unrelated_edit_never_rebinds_or_emits_routes_but_contract_edits_do(bool named)
    {
        var original = SyncCompilation(Imports + TypedRoute + Configure("c.ScanHandlers<Module>(); c.UseMiddleware<Audit>();", named), "Input");
        var audit = CSharpSyntaxTree.ParseText(Imports + """
            [Middleware]
            public sealed class Audit
            {
                public void Before<T>(in T request) { }
            }
            """, SyncParseOptions, "Audit.cs", cancellationToken: TestContext.Current.CancellationToken);
        original = original.AddSyntaxTrees(audit);
        var unrelated = CSharpSyntaxTree.ParseText("class Unrelated { int Number => 1; }", SyncParseOptions, "Other.cs", cancellationToken: TestContext.Current.CancellationToken);
        original = original.AddSyntaxTrees(unrelated);
        var first = Compile(original);
        var edit = original.ReplaceSyntaxTree(unrelated, CSharpSyntaxTree.ParseText("class Unrelated { int Number => 2; }", SyncParseOptions, "Other.cs", cancellationToken: TestContext.Current.CancellationToken));
        var second = Compile(edit, first);
        var steps = second.GetRunResult().Results.Single().TrackedSteps;
        foreach (var name in new[] { "Zendiator.Fusion", "Zendiator.Files" })
        {
            Assert.NotEmpty(steps[name]);
            Assert.All(steps[name].SelectMany(s => s.Outputs), output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        }
        var changed = edit.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Imports + TypedRoute.Replace("Message", "Another").Replace("Receiver", "Second"), SyncParseOptions, "New.cs", cancellationToken: TestContext.Current.CancellationToken));
        var third = Compile(changed, second);
        Assert.Contains(Sources(third), text => text.Contains("SendAsync(global::App.Another", StringComparison.Ordinal));
        Assert.DoesNotContain(Sources(Compile(edit, third)), text => text.Contains("App.Another", StringComparison.Ordinal));
        var modified = edit.ReplaceSyntaxTree(audit, CSharpSyntaxTree.ParseText(audit.ToString().Replace("Before<T>", "After<T>"),
            SyncParseOptions, "Audit.cs", cancellationToken: TestContext.Current.CancellationToken));
        var rebound = Compile(modified, second);
        Assert.Contains(Sources(rebound), text => text.Contains(".After<global::App.Message>", StringComparison.Ordinal));
        Assert.DoesNotContain(Sources(rebound), text => text.Contains(".Before<", StringComparison.Ordinal));
    }

    [Fact]
    public void Invalid_module_signature_does_not_emit_an_invalid_interceptor()
    {
        var source = SyncCompilation(Imports + TypedRoute + """
            [ZendiatorModule]
            public sealed class Bad
            {
                public static void Configure(int number) { }
            }
            """ + Configure("c.AddModule<Bad>();"), "InvalidSignature");
        var token = TestContext.Current.CancellationToken;
        SyncDriver().RunGeneratorsAndUpdateCompilation(source, out var generated, out var diagnostics, token);
        Assert.Equal("ZEN2000", Assert.Single(diagnostics).Id);
        Assert.DoesNotContain(generated.GetDiagnostics(token), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("c.AddModule<Bad>();", "Circular")]
    [InlineData("c.UseMiddleware<Stage>();", "Unsupported parameter")]
    [InlineData("c.UseMiddleware<Stage>(r => r.IsAssignableTo<Message>() || true);", "HasAttribute")]
    public void Invalid_module_content_is_diagnosed(string registration, string message)
    {
        var source = SyncCompilation(Imports + TypedRoute + $$"""
            [ZendiatorModule]
            public sealed class Bad
            {
                public static void Configure(ZendiatorConfiguration c) { {{registration}} }
            }
            public sealed class Stage
            {
                public static void Before(Message request, int unsupported) { }
            }
            """ + Configure("c.AddModule<Bad>();"), "InvalidModule");
        var diagnostics = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken).GetRunResult().Diagnostics;
        Assert.Contains(diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains(message));
    }

    [Fact]
    public void Modules_share_json_metadata_for_a_partial_record_outbox()
    {
        var source = Imports + """
            [GenerateRequestJsonPolymorphism]
            public abstract partial record Outbox;
            public sealed record Place : Outbox, IRequest<int>
            {
                [Handler] public static ValueTask<int> HandleAsync(Place request) => new(1);
            }
            public sealed record Pay : Outbox, IRequest<int>
            {
                [Handler] public static ValueTask<int> HandleAsync(Pay request) => new(2);
            }
            public sealed class Billing;
            public sealed class Shipping;
            public static class Setup
            {
                public static void Add(IServiceCollection services)
                {
                    services.AddZendiator<Billing>();
                    services.AddZendiator<Shipping>();
                }
            }
            """;
        var json = Assert.Single(Sources(Compile(SyncCompilation(source, "Outbox"))), text => text.Contains("JsonDerivedType"));
        Assert.Equal(2, json.Split("JsonDerivedType").Length - 1);
        Assert.Contains("partial record Outbox", json);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Large_composition_limits_dispatch_code_and_route_documentation_separately(bool scoped)
    {
        var input = new StringBuilder(Imports);
        var route = scoped ? TypedRoute.Replace("[Handler]", "[Handler(Lifetime = ServiceLifetime.Scoped)]") : TypedRoute;
        for (var i = 0; i < 151; i++)
            input.AppendLine(route.Replace("Message", $"Message{i}").Replace("Receiver", $"Handler{i}"));
        input.AppendLine(Configure());
        var driver = Compile(SyncCompilation(input.ToString(), "Scale"));
        var file = Assert.Single(driver.GetRunResult().Results.Single().GeneratedSources,
            s => s.HintName.EndsWith(".Composition.g.cs", StringComparison.Ordinal));
        var text = file.SourceText.ToString();
        Assert.Equal(151, text.Split("public ValueTask<int> SendAsync(").Length - 1);
        var docBytes = file.SyntaxTree.GetRoot(TestContext.Current.CancellationToken).DescendantTrivia()
            .Where(t => t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia))
            .Sum(t => Encoding.UTF8.GetByteCount(t.ToFullString()));
        Assert.InRange(Encoding.UTF8.GetByteCount(text) - docBytes, 1, 50_000);
        Assert.InRange(docBytes, 1, 151 * 2 * 224);
    }

    [Theory]
    [InlineData("c.AddModule<Module>();", "ZEN2000")]
    [InlineData("c.AddHandler<Receiver>();", "ZEN0035")]
    [InlineData("if (DateTime.UtcNow.Year > 0) c.ScanHandlers<Module>();", "ZEN2000")]
    [InlineData("c.UseMiddleware<Module>();", "ZEN2000")]
    [InlineData("c.UseMiddleware<Module>(when: r => true);", "ZEN2000")]
    public void Unsupported_registrations_report_the_source_location(string registration, string id)
    {
        var source = SyncCompilation(Imports + TypedRoute.Replace("[Handler]", "") + Configure(registration), "Rejected");
        var driver = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken);
        Assert.Contains(driver.GetRunResult().Diagnostics, d => d.Id == id && d.Location.SourceTree == source.SyntaxTrees.Single());
    }

    [Fact]
    public void Open_generic_constraints_close_only_matching_value_requests()
    {
        var source = Imports + TypedRoute + """
            [Middleware]
            public sealed class Timing<R,T> where R : struct, IRequest<T> where T : struct
            {
                public ValueTask BeforeAsync(R message) => default;
                public void After(R message, T response) { }
            }
            """ + Configure("c.AddOpenMiddleware(typeof(Timing<,>));");
        var text = string.Join("\n", Sources(Compile(SyncCompilation(source, "Closed"))));
        Assert.Contains("Timing<global::App.Message,int>", text);
        Assert.Contains("PoolingAsyncValueTaskMethodBuilder<>", text);
        Assert.DoesNotContain("MakeGenericType", text);
        Assert.DoesNotContain("finally", text);
    }

    [Fact]
    public void Same_module_can_be_registered_at_multiple_sites_without_name_collisions()
    {
        var source = Imports + TypedRoute + Configure() + """
            public static class Other
            {
                public static void Register(IServiceCollection collection)
                {
                    collection.AddZendiator<Module>();
                    collection.AddZendiator();
                }
            }
            """;
        Compile(SyncCompilation(source, "Several"));
    }
}
