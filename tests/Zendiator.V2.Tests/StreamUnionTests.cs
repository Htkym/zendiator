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
