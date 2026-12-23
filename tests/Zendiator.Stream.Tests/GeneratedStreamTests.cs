using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.Stream.Tests;

public sealed record Range(int Count, bool Suspend) : IStreamRequest<int>
{
    public int Produced, Closed;
}

[Handler]
public sealed class Numbers : IStreamHandler<Range, int>
{
    public async IAsyncEnumerable<int> Handle(Range request, [EnumeratorCancellation] CancellationToken token)
    {
        var count = request.Count;
        try
        {
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (request.Suspend)
                    await Task.Yield();
                request.Produced++;
                yield return i;
            }
        }
        finally
        {
            request.Closed++;
        }
    }
}

public sealed record Offset(int Count) : IStreamRequest<int>;

[Handler]
public sealed class StatefulNumbers : IStreamHandler<Offset, int>
{
    private int _last;

    public async IAsyncEnumerable<int> Handle(Offset request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return ++_last;
        }
    }
}

public sealed class GeneratedStreamTests
{
    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddZendiator();
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pooled_iterator_clears_locals_and_runs_finally_after_completion_and_early_stop(bool stop)
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        using var api = new CancellationTokenSource();
        using var enumeration = new CancellationTokenSource();
        var request = new Range(32, false);
        var expected = stop ? 1 : request.Count;
        Assert.Equal(expected, await Read(mediator, request, api.Token, enumeration.Token, stop));
        var start = GC.GetAllocatedBytesForCurrentThread();
        var count = 0;
        for (var i = 0; i < 256; i++)
            count += await Read(mediator, request, api.Token, enumeration.Token, stop);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, allocated);
        Assert.Equal(256 * expected, count);
        Assert.Equal(257 * expected, request.Produced);
        Assert.Equal(257, request.Closed);

        var suspended = new Range(9, true);
        Assert.Equal(stop ? 1 : 9, await Read(mediator, suspended, api.Token, enumeration.Token, stop));
        Assert.Equal((stop ? 1 : 9, 1), (suspended.Produced, suspended.Closed));
        Assert.Equal(257, request.Closed);
    }

    private static async ValueTask<int> Read(IZendiator mediator, Range request,
        CancellationToken api, CancellationToken enumeration, bool stop)
    {
        var count = 0;
        await foreach (var value in mediator.StreamAsync(request, api).WithCancellation(enumeration))
        {
            if (value != count++)
                throw new InvalidOperationException("Items were skipped or duplicated.");
            if (stop)
                break;
        }
        return count;
    }

    [Fact]
    public async Task Iterator_with_instance_state_retains_the_scoped_handler()
    {
        var token = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        var values = new List<int>();
        for (var pass = 0; pass < 2; pass++)
            await foreach (var value in mediator.StreamAsync(new Offset(2), token))
                values.Add(value);
        Assert.Equal([1, 2, 3, 4], values);
    }
}
