using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Lifecycle;

[ZendiatorComposition]
public sealed class Portal;

[Middleware(typeof(Audit))]
public sealed class JournalAttribute(int code) : Attribute
{
    public int Code { get; } = code;
    public string? Scope
    {
        get; set;
    }
}

[Journal(7, Scope = "test")]
[UseMiddleware<Session>]
public sealed record Read(List<string> Trace, Exception? Failure = null) : IRequest<int>, ISyncRequest<int>;

[Middleware]
public sealed class Audit
{
    public long Before<T>(in T request, JournalAttribute settings) where T : ReadBase => settings.Code;
    public long Before(in Read request, JournalAttribute settings)
    {
        request.Trace.Add($"entry-{settings.Scope}");
        return settings.Code;
    }

    public void Finally(in Read request, long state, Exception? error) =>
        request.Trace.Add($"exit-{state}-{error?.Message}");
}

public interface ReadBase;

[Middleware]
public sealed class Session
{
    public Lease Before(Read request) => new(request.Trace);
    public void After(Read request, int value, Lease state) => state.Log.Add("after-" + value);
    public void OnError(Read request, Exception error) => request.Trace.Add("error-" + error.Message);
    public void Finally(Read request, Lease state, Exception? error) => state.Log.Add("finally");
}

public sealed class Lease(List<string> log) : IDisposable, IAsyncDisposable
{
    public List<string> Log { get; } = log;

    public void Dispose() => Log.Add("dispose");
    public async ValueTask DisposeAsync()
    {
        await Task.Yield();
        Log.Add("dispose-async");
    }
}

[Handler]
public sealed class Reader : IRequestHandler<Read, int>, ISyncRequestHandler<Read, int>
{
    public async ValueTask<int> HandleAsync(Read request, CancellationToken token)
    {
        await Task.Yield();
        return Handle(request, token);
    }

    public int Handle(Read request, CancellationToken token)
    {
        request.Trace.Add("handler");
        if (request.Failure != null)
            throw request.Failure;
        return 42;
    }
}

public sealed class MiddlewareTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task State_and_attribute_constants_survive_nested_cleanup(bool asynchronous, bool fail)
    {
        var services = new ServiceCollection();
        services.AddZendiator<Portal>(c => c.AddHandler<Reader>());
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var mediator = provider.GetRequiredService<Generated.Portal.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        var request = new Read([], fail ? new InvalidOperationException("injected") : null);
        Exception? observed = null;
        try
        {
            var result = asynchronous ? await mediator.SendAsync(request, token) : mediator.Send(request, token);
            Assert.Equal(42, result);
        }
        catch (InvalidOperationException error)
        {
            observed = error;
        }
        Assert.Same(request.Failure, observed);
        Assert.Equal(["entry-test", "handler", fail ? "error-injected" : "after-42", "finally",
            asynchronous ? "dispose-async" : "dispose", fail ? "exit-7-injected" : "exit-7-"], request.Trace);
    }
}
