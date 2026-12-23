using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Activation;

public sealed class Counters;
public sealed class Requests;
public readonly record struct Increment : ISyncRequest<int>;
public readonly record struct Read : ISyncRequest<int>;

[Handler(Lifetime = ServiceLifetime.Scoped)]
public struct Counter(List<int> disposed) : ISyncRequestHandler<Increment, int>, IDisposable
{
    private int _count;
    public int Handle(Increment request, CancellationToken token) => ++_count;
    public void Dispose() => disposed.Add(_count);
}

[Middleware]
public sealed class Number
{
    public int Value { get; } = 1;

    public Number()
    {
    }
    private Number(int value) => Value = value;
    public static Number Create(int value) => new(value);
}

[Middleware]
public sealed class Factor(Number number)
{
    private readonly Number _number = number;
    public int Value => _number.Value * 2;
}

[Handler]
public sealed class ReadNumber(Factor factor) : ISyncRequestHandler<Read, int>
{
    private readonly Factor _factor = factor;
    public int Handle(Read request, CancellationToken token) => _factor.Value;
}

public sealed class ActivationTests
{
    [Fact]
    public void A_scoped_value_handler_mutates_and_disposes_the_DI_owned_instance()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        var disposed = new List<int>();
        services.AddSingleton(disposed);
        services.AddZendiator<Counters>(c => c.AddHandler<Counter>());
        using var provider = services.BuildServiceProvider(validateScopes: true);
        for (var i = 0; i < 2; i++)
        {
            using var scope = provider.CreateScope();
            var mediator = scope.ServiceProvider.GetRequiredService<Generated.Counters.IZendiator>();
            Assert.Equal(1, mediator.Send(new Increment(), token));
            Assert.Equal(2, mediator.Send(new Increment(), token));
        }
        Assert.Equal([2, 2], disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nested_stateless_activation_respects_a_scoped_leaf_factory(bool custom)
    {
        var services = new ServiceCollection();
        var next = 0;
        if (custom)
            services.AddScoped(_ => Number.Create(++next));
        services.AddZendiator<Requests>(c => c.AddHandler<ReadNumber>());
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var token = TestContext.Current.CancellationToken;
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var a = first.ServiceProvider.GetRequiredService<Generated.Requests.IZendiator>();
        var b = second.ServiceProvider.GetRequiredService<Generated.Requests.IZendiator>();
        Assert.Equal(!custom, ReferenceEquals(a, b));
        Assert.Equal(2, a.Send(new Read(), token));
        Assert.Equal(custom ? 4 : 2, b.Send(new Read(), token));
        Assert.Equal(2, a.Send(new Read(), token));
    }
}
