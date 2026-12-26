using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Streams;

public sealed class Lists;
public readonly record struct Recent(int Id) : IStreamRequest<int>;
public sealed record Archived(int Id) : IStreamRequest<int>;
public union History(Recent, Archived);

[Middleware]
public sealed class FormatGet<T>
{
    public string Map(T request, int item) => $"#{item}";
}

[Handler]
public sealed class Rows : IStreamHandler<Recent, int>, IStreamHandler<Archived, int>
{
    public IAsyncEnumerable<int> Handle(Recent request, CancellationToken token) => Read(request.Id, token);
    public IAsyncEnumerable<int> Handle(Archived request, CancellationToken token) => Read(-request.Id, token);

    private static async IAsyncEnumerable<int> Read(int id, [EnumeratorCancellation] CancellationToken token)
    {
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        yield return id;
    }
}

public sealed class StreamUnionTests
{
    public readonly record struct Left(int Value) : ISyncRequest<int>;
    public readonly record struct Right(int Value) : ISyncRequest<int>;

    [Union]
    public readonly struct Inline : IUnion
    {
        private readonly int _tag;
        private readonly int _value;

        public Inline(Left value) => (_tag, _value) = (1, value.Value);
        public Inline(Right value) => (_tag, _value) = (2, value.Value);
        public bool HasValue => _tag != 0;
        public object? Value => _tag switch
        {
            1 => new Left(_value),
            2 => new Right(_value),
            _ => null
        };
        public bool TryGetValue(out Left value)
        {
            value = new(_value);
            return _tag == 1;
        }
        public bool TryGetValue(out Right value)
        {
            value = new(_value);
            return _tag == 2;
        }
    }

    [Handler]
    public sealed class Both : ISyncRequestHandler<Left, int>, ISyncRequestHandler<Right, int>
    {
        public int Handle(Left request, CancellationToken cancellationToken) => request.Value;
        public int Handle(Right request, CancellationToken cancellationToken) => -request.Value;
    }

    [Fact]
    public void Inline_cases_dispatch_without_boxing_and_reject_empty_values()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Both>(c =>
        {
            c.AddHandler<Both>();
            c.RequestUnion<Inline>();
        });
        using var provider = services.BuildServiceProvider(true);
        var mediator = provider.GetRequiredService<Generated.Both.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<ArgumentException>(() => mediator.Send(default(Inline), token));
        Inline left = new Left(8);
        Inline right = new Right(3);
        Assert.Equal(5, mediator.Send(left, token) + mediator.Send(right, token));
        var sum = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; ++i)
            sum += mediator.Send(left, token) + mediator.Send(right, token);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(50_000, sum);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public async Task Each_case_exposes_the_mapped_item_type()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Lists>(c =>
        {
            c.AddHandler<Rows>();
            c.AddOpenMiddleware(typeof(FormatGet<>));
            c.RequestUnion<History>();
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Lists.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        var items = new List<string>();
        foreach (History input in new History[] { new Recent(7), new Archived(9) })
            await foreach (var item in mediator.StreamAsync(input, token))
                items.Add(item);
        Assert.Equal(["#7", "#-9"], items);
    }
}
