using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace AsyncExit;

public sealed class AsyncExitTests
{
    public sealed record Read(Exception? Initial, Exception? Observed, Exception? Final) : IRequest<Routes.Result>
    {
        public List<(string Stage, Exception? Error)> Trace { get; } = [];
    }

    [Handler]
    public sealed class Reader : IRequestHandler<Read, Routes.Result>
    {
        public ValueTask<Routes.Result> HandleAsync(Read request, CancellationToken token) =>
            request.Initial == null
                ? new(new Routes.Result(new Routes.Created(1)))
                : ValueTask.FromException<Routes.Result>(request.Initial);
    }

    [Middleware]
    public sealed class Inner
    {
        public async ValueTask OnErrorAsync(Read request, Exception error)
        {
            await Task.Yield();
            request.Trace.Add(("observe", error));
            if (request.Observed != null)
                throw request.Observed;
        }

        public async ValueTask FinallyAsync(Read request, SendExitInfo exit)
        {
            await Task.Yield();
            Assert.Equal(exit.Error == null, exit.Success);
            request.Trace.Add(("finish", exit.Error));
            if (request.Final != null)
                throw request.Final;
        }
    }

    [Middleware]
    public sealed class Outer
    {
        public void OnError(Read request, Exception error) => request.Trace.Add(("outer", error));
    }

    [Middleware]
    public sealed class Reject
    {
        public static Routes.ValidationFailed? Before(Read request) => new(-1);
    }

    [Fact]
    public async Task A_short_circuit_in_a_later_stage_still_awaits_the_outer_finalizer()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Reject>(c =>
        {
            c.AddHandler<Reader>();
            c.UseMiddleware<Inner>();
            c.UseMiddleware<Reject>();
        });
        await using var provider = services.BuildServiceProvider(true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Reject.IZendiator>();
        var read = new Read(null, null, null);
        var result = await mediator.SendAsync(read, TestContext.Current.CancellationToken);
        Assert.Equal(new Routes.ValidationFailed(-1), result.Value);
        Assert.Equal<(string, Exception?)>([("finish", null)], read.Trace);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Suspended_exit_callbacks_observe_and_propagate_the_latest_failure(bool replace, bool finish)
    {
        var services = new ServiceCollection();
        services.AddZendiator<AsyncExitTests>(c =>
        {
            c.AddHandler<Reader>();
            c.UseMiddleware<Outer>();
            c.UseMiddleware<Inner>();
        });
        await using var provider = services.BuildServiceProvider(true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.AsyncExitTests.IZendiator>();
        var read = new Read(new FormatException(), replace ? new ApplicationException() : null,
            finish ? new InvalidOperationException() : null);
        var escaped = await Record.ExceptionAsync(async () => { await mediator.SendAsync(read, TestContext.Current.CancellationToken); });
        var observed = read.Observed ?? read.Initial;
        var expected = read.Final ?? observed;
        Assert.Same(expected, escaped);
        Assert.Equal<(string, Exception?)>([("observe", read.Initial), ("finish", observed), ("outer", expected)], read.Trace);
    }
}
