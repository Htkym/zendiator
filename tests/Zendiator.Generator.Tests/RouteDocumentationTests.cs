using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Zendiator.SourceGenerator;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Fact]
    public void Typed_routes_link_the_selected_implementations_in_dispatch_order()
    {
        var code = Imports + """
            public sealed record Find : IRequest<int>;
            public sealed record Read : IRequest<int>;
            public union Query(Find, Read);
            [Handler(Lifetime = ServiceLifetime.Scoped)]
            public sealed class Queries : IRequestHandler<Find, int>, IRequestHandler<Read, int>
            {
                public ValueTask<int> HandleAsync(Find request, CancellationToken ct) => new(1);
                ValueTask<int> IRequestHandler<Read, int>.HandleAsync(Read request, CancellationToken ct) => new(2);
            }
            [Middleware]
            public sealed class Gate<T> where T : IRequest<int>
            {
                public ValueTask BeforeAsync(T request) => default;
            }
            public sealed record Saved : INotification
            {
                [Handler] public static void Log(Saved message) { }
            }
            public sealed record Save : ISyncRequest<int>
            {
                [Handler] public static Cascaded<int, Saved> Store(Save request) => new(1, new());
            }
            public sealed record Batch : ISyncMultiRequest<int>
            {
                [Handler] public static int First(Batch request) => 1;
                [Handler] public static int Last(Batch request) => 2;
            }
            public sealed record Count : IMultiRequest<int>
            {
                [Handler] public static ValueTask<int> Run(Count request) => new(3);
            }
            public sealed record Rows : IStreamRequest<int>
            {
                [Handler] public static async System.Collections.Generic.IAsyncEnumerable<int> Read(Rows request)
                {
                    await Task.Yield();
                    yield return 1;
                }
            }
            """ + Configure("c.AddOpenMiddleware(typeof(Gate<>)); c.RequestUnion<Query>();");
        var token = TestContext.Current.CancellationToken;
        var parse = SyncParseOptions.WithDocumentationMode(DocumentationMode.Diagnose);
        var input = SyncCompilation(code, "Links").RemoveAllSyntaxTrees()
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(code, parse, "App.cs", cancellationToken: token));
        SyncDriver().WithUpdatedParseOptions(parse).RunGeneratorsAndUpdateCompilation(input, out var output, out var issues, token);
        Assert.Empty(issues);
        using var xml = new MemoryStream();
        var emit = output.Emit(Stream.Null, xmlDocumentationStream: xml, cancellationToken: token);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        xml.Position = 0;
        var docs = XDocument.Load(xml).Descendants("member").ToDictionary(m => (string)m.Attribute("name")!);
        foreach (var name in new[] { "IZendiator", "Mediator" })
        {
            var mediator = output.GetTypeByMetadataName("App.Generated.Module." + name)!;
            var generated = Assert.Single(mediator.GetAttributes(), a => a.AttributeClass!.Name == "GeneratedCodeAttribute");
            Assert.Equal(typeof(ZendiatorGenerator).Assembly.GetName().Version!.ToString(3), generated.ConstructorArguments[1].Value);
            foreach (var method in mediator.GetMembers().OfType<IMethodSymbol>().Where(m =>
                         m.Name is "Send" or "SendAsync" or "SendAll" or "SendAllAsync" or "Publish" or "PublishAsync" or "StreamAsync" or "StreamSource"))
            {
                var doc = docs[method.GetDocumentationCommentId()!];
                var summary = doc.Element("summary")!;
                Assert.NotEmpty(doc.Elements("seealso"));
                foreach (var link in doc.Descendants().Attributes("cref"))
                    Assert.True(DocumentationCommentId.GetFirstSymbolForDeclarationId(link.Value, output) != null, link.Value);
                var path = summary.Descendants("see").Select(e => (string)e.Attribute("cref")!).ToArray();
                switch (method.Parameters[0].Type.Name)
                {
                    case "Find" or "Read":
                        Assert.StartsWith("T:App.Gate", path[0]);
                        if (method.Parameters[0].Type.Name == "Find")
                            Assert.StartsWith("M:App.Queries.HandleAsync(App.Find,", path[1]);
                        else
                        {
                            Assert.Equal("T:App.Queries", path[1]);
                            Assert.StartsWith("M:Zendiator.IRequestHandler`2.HandleAsync(", path[2]);
                        }
                        Assert.Contains("sync-split", summary.Value);
                        Assert.Contains("fused-scoped", summary.Value);
                        break;
                    case "Save":
                        Assert.Equal(["M:App.Save.Store(App.Save)", "T:App.Saved"], path);
                        break;
                    case "Batch":
                        Assert.Equal(["M:App.Batch.First(App.Batch)", "M:App.Batch.Last(App.Batch)"], path);
                        break;
                    case "Rows":
                        Assert.Contains("pooled-cursor", summary.Value);
                        break;
                }
            }
        }
    }
}
