using Xunit;
using Zendiator;
using Zendiator.Testing;

namespace Routes;

public sealed record Nested(int Value) : IRequest<int>;
public sealed record Root(int Value) : IRequest<int>;

[Handler]
public sealed class RootHandler(TestMediator sender) : IRequestHandler<Root, int>
{
    public ValueTask<int> HandleAsync(Root request, CancellationToken token) =>
        sender.SendAsync(new Nested(request.Value + 1), token);
}

[Middleware]
public sealed class Scale(int factor)
{
    public int After(Root request, int result) => result * factor;
}

public class TestingTests
{
    [Fact]
    public async Task Supplied_middleware_wraps_the_real_handler_and_spy_replaces_only_its_subrequest()
    {
        var spy = new ZendiatorSpy();
        spy.Replace<Nested, int>((n, t) => new(n.Value * 3));
        var mediator = ZendiatorTest.Create<RootHandler>(middlewares: [new Scale(2)], spy: spy);
        var result = await mediator.SendAsync(new Root(6), TestContext.Current.CancellationToken);
        Assert.Equal(42, result);
        Assert.Equal([new Root(6), new Nested(7)], spy.Calls);
    }
}
