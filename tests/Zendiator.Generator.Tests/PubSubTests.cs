using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;
using Zendiator.SourceGenerator;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Fact]
    public async Task Lost_subscription_warning_distinguishes_explicit_discard_and_ownership()
    {
        var source = SyncCompilation(Imports + """
            public class Consumer
            {
                public void Listen(Zendiator.PubSub.ISubscriber<int> events)
                {
                    events.Subscribe(n => { });
                    events.SubscribeAsync((n, ct) => default);
                    _ = events.Subscribe(n => { });
                    using var handle = events.Subscribe(n => { });
                }
            }
            """, "Subscriptions");
        var result = await source.WithAnalyzers([new CallSiteAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Length);
        Assert.All(result, issue =>
        {
            Assert.Equal("ZEN2030", issue.Id);
            Assert.Equal(DiagnosticSeverity.Warning, issue.Severity);
        });
    }

    [Fact]
    public void Referencing_pubsub_does_not_enable_the_bridge()
    {
        var compilation = SyncCompilation(Imports + TypedRoute + Configure(), "Inactive");
        var files = Sources(Compile(compilation));
        Assert.DoesNotContain(files, code => code.Contains("PubSub") || code.Contains("_topic"));
    }
}
