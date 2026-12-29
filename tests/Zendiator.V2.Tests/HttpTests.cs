using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using Zendiator;
using Zendiator.PubSub;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace HttpRoutes;

public sealed class Web;
public sealed class Removal;
public enum State
{
    New, Done
}

[Authorize("catalog")]
public abstract record CatalogRequest;

[MapGet("/items/{id}")]
[Authorize("reader", Roles = "staff", AuthenticationSchemes = "Cookies")]
[Tags("Items", "Inventory")]
public sealed record Find(int Id, string Text, State State, decimal? Price, int Page = 1) : CatalogRequest, IRequest<string>;

[MapDelete("/items/{id}")]
public readonly record struct Remove(int Id) : ISyncRequest;

[MapPost("/items")]
[MapPut("/items")]
[MapPatch("/items")]
public sealed record Change(string Name) : IRequest<ChangeResult>;

[HttpStatus(202)]
public sealed record AcceptedCreated(string Value);
public sealed record ItemNotFound;
public sealed record ItemConflictError;
public sealed record ItemUnauthorized;
public sealed record ItemUnauthorizedError;
public sealed record ItemNoContent;
public sealed record InvalidName : IValidationErrors
{
    public IReadOnlyDictionary<string, string[]> Errors => new Dictionary<string, string[]> { ["name"] = ["required"] };
}

public union ChangeResult(AcceptedCreated, InvalidName, ItemNotFound, ItemConflictError, ItemUnauthorized, ItemUnauthorizedError, ItemNoContent);

[Middleware]
public sealed class ValidateName
{
    public static InvalidName? Before(in Change request) => request.Name.Length == 0 ? new() : null;
}

[MapSse("/events/{count}", EventType = "progress")]
[AllowAnonymous]
public sealed record Updates(int Count) : IStreamRequest<string>;

[Authorize("notes")]
public sealed record Note(int Id) : IRequest<string>, ISyncRequest<string>;

[Handler]
public sealed class Notes : IRequestHandler<Note, string>, ISyncRequestHandler<Note, string>
{
    [HttpGet("/notes/{id}"), HttpDelete("/notes/{id}")]
    public string Handle(Note request, CancellationToken token) => $"sync:{request.Id}";

    [HttpPost("/notes"), HttpPut("/notes"), HttpPatch("/notes")]
    [Authorize(Roles = "editor")]
    public ValueTask<string> HandleAsync(Note request, CancellationToken token) => new($"async:{request.Id}");
}

[Handler]
public sealed class Lookup : IRequestHandler<Find, string>
{
    public ValueTask<string> HandleAsync(Find request, CancellationToken cancellationToken) =>
        new(FormattableString.Invariant($"{request.Id},{request.Text},{request.State},{request.Price},{request.Page}"));
}

[Handler]
public sealed class Delete : ISyncRequestHandler<Remove>
{
    public void Handle(Remove request, CancellationToken cancellationToken) => cancellationToken.ThrowIfCancellationRequested();
}

[Handler]
public sealed class Edit : IRequestHandler<Change, ChangeResult>
{
    public ValueTask<ChangeResult> HandleAsync(Change request, CancellationToken cancellationToken) =>
        new(request.Name switch
        {
            "missing" => new ChangeResult(new ItemNotFound()),
            "conflict" => new ChangeResult(new ItemConflictError()),
            "login" => new ChangeResult(new ItemUnauthorized()),
            "denied" => new ChangeResult(new ItemUnauthorizedError()),
            "empty" => new ChangeResult(new ItemNoContent()),
            _ => new ChangeResult(new AcceptedCreated(request.Name))
        });
}

[Handler]
public sealed class PublishUpdates : IStreamHandler<Updates, string>
{
    public async IAsyncEnumerable<string> Handle(Updates request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < request.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return $"row\n{i}";
        }
    }
}

[MapSse("/jobs/{id}", EventType = "job")]
public sealed record JobUpdates(int Id) : IStreamRequest<int>;

[Handler]
public sealed class JobFeed(ISubscriber<int, int> subscriber) : IStreamHandler<JobUpdates, int>
{
    public IAsyncEnumerable<int> Handle(JobUpdates request, CancellationToken cancellationToken) =>
        subscriber.StreamAsync(request.Id, cancellationToken: cancellationToken);
}

public sealed class HttpTests
{
    private static WebApplication Build(bool removal = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddZendiator<Web>(c =>
        {
            c.AddHandler<Lookup>();
            c.AddHandler<Delete>();
            c.AddHandler<Edit>();
            c.AddHandler<Notes>();
            c.AddHandler<PublishUpdates>();
            c.UseMiddleware<ValidateName>();
        });
        builder.Services.AddZendiator<Removal>(c => c.AddHandler<Delete>());
        var app = builder.Build();
        if (removal)
            app.MapZendiatorEndpoints<Removal>();
        else
            app.MapZendiatorEndpoints<Web>();
        return app;
    }

    private static IEnumerable<RouteEndpoint> Routes(IEndpointRouteBuilder app) =>
        app.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>();

    private static RouteEndpoint Route(WebApplication app, string method, string path = "/items") =>
        Routes(app).Single(e => e.RoutePattern.RawText == path && e.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Contains(method));

    private sealed class RequestServices(IServiceProvider provider) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IOptions<JsonOptions>)
            ? throw new InvalidOperationException("Resolved JSON configuration during dispatch.")
            : provider.GetService(serviceType);
    }

    private static async Task<DefaultHttpContext> Invoke(WebApplication app, RouteEndpoint endpoint,
        string? query = null, string? input = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var context = new DefaultHttpContext
        {
            RequestServices = new RequestServices(scope.ServiceProvider),
            RequestAborted = TestContext.Current.CancellationToken
        };
        context.Request.RouteValues["id"] = "17";
        context.Request.RouteValues["count"] = 2;
        context.Request.QueryString = new QueryString(query);
        if (input != null)
        {
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(input));
        }
        context.Response.Body = new MemoryStream();
        await endpoint.RequestDelegate!(context);
        return context;
    }

    private static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    [Fact]
    public async Task Route_groups_combine_request_metadata_with_group_conventions()
    {
        await using var app = Build();
        var group = app.MapGroup("/v1");
        group.MapZendiatorEndpoints<Web>().RequireAuthorization("group");
        var find = Route(app, "GET", "/v1/items/{id}");
        Assert.Equal(["Items", "Inventory"], find.Metadata.GetRequiredMetadata<ITagsMetadata>().Tags);
        var policies = find.Metadata.GetOrderedMetadata<IAuthorizeData>();
        Assert.Equal(["group", "catalog", "reader"], policies.Select(p => p.Policy));
        Assert.Equal("staff", policies[2].Roles);
        Assert.Equal("Cookies", policies[2].AuthenticationSchemes);
        Assert.Null(find.Metadata.GetMetadata<IAllowAnonymous>());
        var updates = Route(app, "GET", "/v1/events/{count}");
        Assert.NotNull(updates.Metadata.GetMetadata<IAllowAnonymous>());
    }

    [Fact]
    public async Task Mvc_verbs_invoke_the_decorated_method_and_keep_its_policies()
    {
        await using var app = Build();
        foreach (var method in new[] { "GET", "DELETE" })
        {
            var endpoint = Route(app, method, "/notes/{id}");
            Assert.Equal("notes", Assert.Single(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
            Assert.Equal("\"sync:17\"", Body(await Invoke(app, endpoint)));
        }
        foreach (var method in new[] { "POST", "PUT", "PATCH" })
        {
            var endpoint = Route(app, method, "/notes");
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.Equal("notes", policies[0].Policy);
            Assert.Equal("editor", policies[1].Roles);
            Assert.Equal("\"async:7\"", Body(await Invoke(app, endpoint, input: """{"id":7}""")));
        }
    }

    [Fact]
    public async Task Named_routes_bind_the_path_before_the_query_and_support_optional_parameters()
    {
        await using var app = Build();
        var get = Route(app, "GET", "/items/{id}");
        Assert.Null(get.Metadata.GetMetadata<IAcceptsMetadata>());
        Assert.Equal("\"17,ok,Done,,1\"", Body(await Invoke(app, get, "?id=9&text=ok&state=done")));
        Assert.Equal("\"17,ok,New,5.25,4\"", Body(await Invoke(app, get, "?text=ok&state=New&price=5.25&page=4")));
        foreach (var query in new[] { "?text=ok", "?text=x&text=y&state=New", "?text=ok&state=unknown", "?text=ok&state=7", "?text=ok&state=New&price=X" })
        {
            var error = await Assert.ThrowsAsync<BadHttpRequestException>(() => Invoke(app, get, query));
            Assert.Equal(400, error.StatusCode);
        }
        await using var removal = Build(removal: true);
        var only = Assert.Single(Routes(removal));
        Assert.Equal("DELETE", Assert.Single(only.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods));
        var deleted = await Invoke(removal, only);
        Assert.Equal(204, deleted.Response.StatusCode);
        Assert.Empty(Body(deleted));
    }

    [Fact]
    public async Task Json_actions_and_short_circuits_agree_with_their_openapi_metadata()
    {
        await using var app = Build();
        foreach (var method in new[] { "POST", "PUT", "PATCH" })
        {
            var endpoint = Route(app, method);
            Assert.Equal(typeof(Change), endpoint.Metadata.GetRequiredMetadata<IAcceptsMetadata>().RequestType);
            var responses = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().ToDictionary(m => m.StatusCode);
            Assert.Equal(typeof(AcceptedCreated), responses[202].Type);
            Assert.Equal(typeof(HttpValidationProblemDetails), responses[400].Type);
            var success = await Invoke(app, endpoint, input: """{"name":"item"}""");
            Assert.Equal(202, success.Response.StatusCode);
            Assert.Equal("""{"value":"item"}""", Body(success));
            var invalid = await Invoke(app, endpoint, input: """{"name":""}""");
            Assert.Equal(400, invalid.Response.StatusCode);
            using var problem = JsonDocument.Parse(Body(invalid));
            Assert.Equal("required", problem.RootElement.GetProperty("errors").GetProperty("name")[0].GetString());
            foreach (var (name, status) in new[] { ("missing", 404), ("conflict", 409), ("login", 401), ("denied", 403), ("empty", 204) })
            {
                var context = await Invoke(app, endpoint, input: $$"""{"name":"{{name}}"}""");
                Assert.Equal(status, context.Response.StatusCode);
                if (status == 204)
                    Assert.Empty(Body(context));
                else
                {
                    Assert.Equal(typeof(ProblemDetails), responses[status].Type);
                    Assert.StartsWith("application/problem+json", context.Response.ContentType, StringComparison.Ordinal);
                }
            }
        }
        var bad = await Assert.ThrowsAsync<BadHttpRequestException>(() => Invoke(app, Route(app, "POST"), input: "{}{"));
        Assert.Equal(400, bad.StatusCode);
    }

    [Fact]
    public async Task Keyed_subscription_drives_sse_and_unsubscribes_when_the_request_ends()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddZendiator<JobFeed>(c =>
        {
            c.AddHandler<JobFeed>();
            c.UsePubSub();
        });
        await using var app = builder.Build();
        app.MapZendiatorEndpoints<JobFeed>();
        await using var scope = app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var context = new DefaultHttpContext { RequestServices = sp, RequestAborted = cancellation.Token };
        context.Request.RouteValues["id"] = "17";
        var pipe = new Pipe();
        context.Response.Body = pipe.Writer.AsStream();
        var request = Route(app, "GET", "/jobs/{id}").RequestDelegate!(context);
        var sub = sp.GetRequiredService<ISubscriber<int, int>>();
        Assert.Equal(1, sub.GetSubscriberCount(17));
        var publisher = sp.GetRequiredService<IPublisher<int, int>>();
        await publisher.PublishAsync(7, 9, cancellation.Token);
        await publisher.PublishAsync(17, 42, cancellation.Token);
        using var reader = new StreamReader(pipe.Reader.AsStream());
        Assert.Equal("event: job", await reader.ReadLineAsync(cancellation.Token));
        Assert.Equal("data: 42", await reader.ReadLineAsync(cancellation.Token));
        Assert.Empty((await reader.ReadLineAsync(cancellation.Token))!);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(0, sub.TotalSubscriberCount);
        await pipe.Writer.CompleteAsync();
    }

    [Fact]
    public async Task Sse_flushes_json_frames_and_disposes_the_subscription_on_disconnect()
    {
        await using var app = Build();
        var endpoint = Route(app, "GET", "/events/{count}");
        var context = await Invoke(app, endpoint);
        Assert.Equal("text/event-stream", context.Response.ContentType);
        Assert.Equal("event: progress\ndata: \"row\\n0\"\n\nevent: progress\ndata: \"row\\n1\"\n\n", Body(context));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var closed = false;
        async IAsyncEnumerable<int> Subscribe([EnumeratorCancellation] CancellationToken token = default)
        {
            try
            {
                yield return 1;
                await cancellation.CancelAsync();
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                closed = true;
            }
        }
        var other = new DefaultHttpContext { RequestServices = app.Services, RequestAborted = cancellation.Token };
        other.Response.Body = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ZendiatorHttp.WriteSseAsync(other, Subscribe(TestContext.Current.CancellationToken)));
        Assert.True(closed);
        Assert.Equal("data: 1\n\n", Body(other));
    }
}
