using Xunit;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Fact]
    public void Plan_links_http_responses_and_follow_up_delivery_to_the_selected_route()
    {
        var source = SyncCompilation(Imports + """
            public sealed record Sent : INotification;
            public sealed record Created;
            [MapPost("/orders")]
            public sealed record Place : IRequest<Created>
            {
                [Handler] public static ValueTask<Cascaded<Created, Sent>> HandleAsync(Place order) => throw new NotImplementedException();
            }
            [MapSse("/events")]
            public sealed record Events : IStreamRequest<int>
            {
                [Handler] public static System.Collections.Generic.IAsyncEnumerable<int> Handle(Events request) => throw new NotImplementedException();
            }
            """ + Configure().Replace("\"module\"", "EmitExecutionPlan = true"), "Plan");
        var driver = Compile(source);
        var plan = Assert.Single(Sources(driver), s => s.Contains("flowchart LR"));
        var diagnostics = driver.GetRunResult().Diagnostics.Where(d => d.Id == "ZEN2100");
        Assert.Contains(diagnostics, d => d.GetMessage().StartsWith("SendAsync Place", StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.GetMessage().StartsWith("StreamAsync Events", StringComparison.Ordinal));
        var parts = plan.Split("flowchart LR");
        Assert.All(parts, part =>
        {
            Assert.Contains("POST /orders → 201", part);
            Assert.Contains("GET /events → 200 (SSE)", part);
            Assert.Contains("Notification App.Sent", part);
        });
    }

    [Fact]
    public void Sse_and_get_cannot_share_the_same_http_method_and_pattern()
    {
        var source = SyncCompilation(Imports + """
            [MapGet("/orders")]
            public sealed record Find : IRequest<int>
            {
                [Handler] public static ValueTask<int> HandleAsync(Find request) => new(1);
            }
            [MapSse("/ORDERS")]
            public sealed record Events : IStreamRequest<int>
            {
                [Handler] public static System.Collections.Generic.IAsyncEnumerable<int> Handle(Events request) => throw new NotImplementedException();
            }
            """ + Configure(), "Duplicate");
        var driver = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken);
        Assert.Contains(driver.GetRunResult().Diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains("Duplicate HTTP GET", StringComparison.Ordinal));
    }
}
