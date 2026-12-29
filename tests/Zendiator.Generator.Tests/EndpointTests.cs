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
    public void Static_http_handlers_support_group_chaining_and_detect_duplicate_request_routes()
    {
        var source = Imports + """
            public sealed record Find(int Id) : IRequest<int>
            {
                [Handler, Microsoft.AspNetCore.Mvc.HttpGet("/orders/{id}")]
                public static ValueTask<int> HandleAsync(Find request) => new(request.Id);
            }
            public static class Routes
            {
                public static Microsoft.AspNetCore.Routing.RouteGroupBuilder Map(Microsoft.AspNetCore.Routing.RouteGroupBuilder group)
                    => group.MapZendiatorEndpoints();
            }
            """ + Configure();
        Compile(SyncCompilation(source, "StaticHttp"));
        var duplicate = source.Replace("public sealed record Find", "[MapGet(\"/orders/{id}\")] public sealed record Find");
        var driver = SyncDriver().RunGenerators(SyncCompilation(duplicate, "Duplicate"), TestContext.Current.CancellationToken);
        Assert.Contains(driver.GetRunResult().Diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains("Duplicate HTTP GET", StringComparison.Ordinal));
    }

    [Fact]
    public void Multi_request_cannot_borrow_anonymous_access_from_one_handler()
    {
        var source = SyncCompilation(Imports + """
            [MapPost("/orders"), Microsoft.AspNetCore.Authorization.Authorize]
            public sealed record Order : IMultiRequest<int>
            {
                [Handler, Microsoft.AspNetCore.Authorization.AllowAnonymous]
                public static ValueTask<int> First(Order request) => new(1);
                [Handler]
                public static ValueTask<int> Second(Order request) => new(2);
            }
            """ + Configure(), "ConflictingMetadata");
        var driver = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken);
        Assert.Contains(driver.GetRunResult().Diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains("HTTP metadata", StringComparison.Ordinal));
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
