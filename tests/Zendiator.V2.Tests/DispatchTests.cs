using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Routes;

[ZendiatorComposition(EmitExecutionPlan = true)]
public sealed class App;

public interface ITracked;
public readonly record struct Query(int Value) : ITracked, IRequest<int>, ISyncRequest<int>;
public sealed record Other(int Value) : IRequest<int>, ISyncRequest<int>;
public union Both(Query, Other);

[Handler]
public sealed class Double : IRequestHandler<Query, int>, ISyncRequestHandler<Query, int>
{
    public ValueTask<int> HandleAsync(Query request, CancellationToken token) => new(request.Value * 2);
    public int Handle(Query request, CancellationToken token) => request.Value * 2;
}

[Handler]
public sealed class Triple : IRequestHandler<Other, int>, ISyncRequestHandler<Other, int>
{
    public ValueTask<int> HandleAsync(Other request, CancellationToken token) => new(request.Value * 3);
    public int Handle(Other request, CancellationToken token) => request.Value * 3;
}

[Middleware]
public sealed class Increment<R, T> where R : ITracked
{
    public static Increment<R, T>? Last
    {
        get; private set;
    }
    public T After(R request, T response) => response;
    public void Before(in R request) => Last = this;
}

public sealed record ValidationFailed(int Value);
public sealed record Created(int Id);
public union Result(ValidationFailed, Created);
public sealed record Command(int Value) : IRequest<Result>
{
    [Handler]
    public static ValueTask<Result> HandleAsync(Command command, CancellationToken token)
        => new(new Result(new Created(command.Value)));
}

[Middleware]
public sealed class Validate
{
    public static ValidationFailed? Before(in Command command) => command.Value < 0 ? new(command.Value) : null;
}

public readonly record struct Range(int Count) : IStreamRequest<int>;
[Handler]
public sealed class Numbers : IStreamHandler<Range, int>
{
    public async IAsyncEnumerable<int> Handle(Range request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i;
        }
    }
}

public class DispatchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Named_and_default_compositions_share_typed_dispatch(bool custom)
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        if (custom)
            services.AddScoped<Increment<Query, int>>();
        services.AddZendiator<App>(c =>
        {
            c.ScanHandlers<App>();
            c.AddOpenMiddleware(typeof(Increment<,>));
            c.UseMiddleware<Validate>();
            c.RequestUnion<Both>();
        });
        services.AddZendiator(c =>
        {
            c.AddHandler<Double>();
            c.AddHandler<Triple>();
            c.AddOpenMiddleware(typeof(Increment<,>));
            c.RequestUnion<Both>();
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
        var other = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var middleware = Assert.Single(scope.ServiceProvider.GetServices<Increment<Query, int>>());
        Assert.Equal(6, mediator.Send(new Query(3), token));
        Assert.Same(middleware, Increment<Query, int>.Last);
        Assert.Equal(8, await mediator.SendAsync(new Query(4), token));
        Assert.Equal(9, mediator.Send(new Both(new Other(3)), token));
        Assert.Equal(8, await other.SendAsync(new Both(new Query(4)), token));
        Assert.Same(middleware, Increment<Query, int>.Last);
        Assert.Equal(6, other.Send(new Both(new Other(2)), token));
        await using var second = provider.CreateAsyncScope();
        var next = second.ServiceProvider.GetRequiredService<Increment<Query, int>>();
        Assert.Equal(!custom, ReferenceEquals(middleware, next));
        Assert.Equal(6, second.ServiceProvider.GetRequiredService<IZendiator>().Send(new Query(3), token));
        Assert.Same(next, Increment<Query, int>.Last);
        Assert.Equal(8, await mediator.SendObjectAsync(new Query(4), token));
        Assert.True(mediator.TrySendAsync(new Other(5), out var sent, token));
        Assert.Equal(15, await sent);
        Assert.False(mediator.TrySendAsync("unknown", out _, token));
        Assert.False(mediator.TrySendAsync(null!, out _, token));
        Assert.IsType<Created>((await mediator.SendAsync(new Command(1), token)).Value);
        Assert.Equal(new ValidationFailed(-1), (await mediator.SendAsync(new Command(-1), token)).Value);
        var items = new List<int>();
        await foreach (var item in mediator.StreamAsync(new Range(3), token))
            items.Add(item);
        Assert.Equal([0, 1, 2], items);
    }
}
