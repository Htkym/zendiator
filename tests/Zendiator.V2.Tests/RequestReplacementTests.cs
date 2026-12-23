using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Lifecycle;

public sealed class Replacements;
public sealed class SimpleHooks;

[Middleware]
public sealed class Stop
{
    public void Before(in Step request, CancellationToken token)
    {
        request.Log.Add(token.CanBeCanceled ? "active" : "none");
        request.Cancel?.Cancel();
    }
}

public readonly record struct Step(int Number, List<string> Log, bool Fail, CancellationTokenSource? Cancel)
    : IRequest<int>, ISyncRequest<int>, IStreamRequest<int>;

[Middleware]
public sealed class Advance
{
    public Step Before(Step request)
    {
        if (request.Number == 1)
            request.Cancel?.Cancel();
        return request with
        {
            Number = request.Number + 1
        };
    }

    public int Map(Step request, int item) => 10 * item + request.Number;

    public void After(Step request)
    {
        request.Log.Add($"after{request.Number}");
        if (request.Fail)
            throw new InvalidOperationException("after");
    }

    public void OnError(Step request, Exception error) => request.Log.Add($"error{request.Number}");
    public void Finally(Step request) => request.Log.Add($"exit{request.Number}");
}

[Handler]
public sealed class CurrentStep : IRequestHandler<Step, int>, ISyncRequestHandler<Step, int>
{
    public int Handle(Step request, CancellationToken token) => request.Number;
    public async ValueTask<int> HandleAsync(Step request, CancellationToken token)
    {
        await Task.Yield();
        return request.Number;
    }
}

[Handler]
public sealed class Steps : IStreamHandler<Step, int>
{
    public async IAsyncEnumerable<int> Handle(Step request, [EnumeratorCancellation] CancellationToken token)
    {
        await Task.Yield();
        yield return request.Number;
    }
}

public sealed class RequestReplacementTests
{
    [Fact]
    public void Cancellation_in_a_shared_hook_stops_the_next_stage()
    {
        var services = new ServiceCollection();
        services.AddZendiator<SimpleHooks>(c =>
        {
            c.AddHandler<CurrentStep>();
            c.UseMiddleware<Stop>();
            c.UseMiddleware<Stop>();
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var mediator = provider.GetRequiredService<Generated.SimpleHooks.IZendiator>();
        var request = new Step(7, [], false, null);
        Assert.Equal(7, mediator.Send(request, CancellationToken.None));
        Assert.Equal(["none", "none"], request.Log);
        request.Log.Clear();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var stopped = new Step(7, request.Log, false, source);
        var error = Assert.ThrowsAny<OperationCanceledException>(() => mediator.Send(stopped, source.Token));
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(["active"], request.Log);
        Assert.ThrowsAny<OperationCanceledException>(() => mediator.Send(stopped, source.Token));
        Assert.Equal(["active"], request.Log);
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("async")]
    [InlineData("stream")]
    public async Task Each_stage_unwinds_with_its_own_request(string family)
    {
        var services = new ServiceCollection();
        services.AddZendiator<Replacements>(c =>
        {
            c.AddHandler<CurrentStep>();
            c.AddHandler<Steps>();
            c.UseMiddleware<Advance>();
            c.UseMiddleware<Advance>();
            c.UseMiddleware<Advance>();
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var mediator = provider.GetRequiredService<Generated.Replacements.IZendiator>();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = source.Token;
        var request = new Step(0, [], false, null);
        async Task Dispatch(Step input)
        {
            if (family == "stream")
            {
                var items = new List<int>();
                await foreach (var item in mediator.StreamAsync(input, token))
                    items.Add(item);
                Assert.Equal([3321], items);
            }
            else
                Assert.Equal(3, family == "sync" ? mediator.Send(input, token) : await mediator.SendAsync(input, token));
        }

        await Dispatch(request);
        Assert.Equal(["after3", "exit3", "after2", "exit2", "after1", "exit1"], request.Log);
        request.Log.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Dispatch(request with { Fail = true }));
        Assert.Equal(["after3", "error3", "exit3", "error2", "exit2", "error1", "exit1"], request.Log);
        request.Log.Clear();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Dispatch(request with { Cancel = source }));
        Assert.Equal(["error2", "exit2", "error1", "exit1"], request.Log);
    }
}
