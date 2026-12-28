using System.Runtime.CompilerServices;
using CsCheck;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Zendiator.Stream.Tests;

public sealed class Batches;

[UseMiddleware<SelectRows>]
[UseMiddleware<ScaleRows>]
public sealed record Batch(int Start, int Count, int Factor, int Divisor, bool Suspend) : IStreamRequest<int>
{
    public int Closed;
}

[Middleware]
public sealed class SelectRows
{
    public static bool Accept(Batch request, int item) => item % request.Divisor == 0;
}

[Middleware]
public sealed class ScaleRows
{
    public static int Map(Batch request, int item) => request.Factor * item;
}

[Handler(RequirePooledStream = true)]
public sealed class BatchHandler : IStreamHandler<Batch, int>
{
    public async IAsyncEnumerable<int> Handle(Batch request, [EnumeratorCancellation] CancellationToken token)
    {
        try
        {
            for (var i = 0; i < request.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                if (request.Suspend)
                    await Task.Yield();
                yield return request.Start + i;
            }
        }
        finally
        {
            request.Closed++;
        }
    }
}

public sealed class StreamPropertyTests
{
    [Fact]
    public async Task Filtering_a_transformed_stream_preserves_the_ordered_prefix_and_releases_each_lease()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Batches>(c => c.AddHandler<BatchHandler>());
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var mediator = provider.GetRequiredService<Generated.Batches.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        await Gen.Select(Gen.Int[-100, 100], Gen.Int[0, 32], Gen.Int[-9, 9], Gen.Int[1, 11], Gen.Bool, Gen.Int[1, 33])
            .SampleAsync(async (start, count, factor, divisor, suspend, take) =>
            {
                var request = new Batch(start, count, factor, divisor, suspend);
                var stream = mediator.StreamAsync(request, token);
                var all = Enumerable.Range(start, count).Select(i => i * factor).Where(value => value % divisor == 0).ToArray();
                var actual = new List<int>();
                await foreach (var value in stream)
                {
                    actual.Add(value);
                    if (actual.Count == take)
                        break;
                }
                Assert.Equal(all.Take(take), actual);
                Assert.Equal(1, request.Closed);
                actual.Clear();
                await foreach (var value in stream)
                    actual.Add(value);
                Assert.Equal(all, actual);
                Assert.Equal(2, request.Closed);
                actual.Clear();
                await stream.ConsumeAsync(new Take(actual, take));
                Assert.Equal(all.Take(take), actual);
                Assert.Equal(3, request.Closed);
            }, iter: 10_000);
    }

    private sealed class Take(List<int> values, int limit) : IStreamSink<int>
    {
        public ValueTask<bool> OnNextAsync(int item, CancellationToken cancellationToken)
        {
            values.Add(item);
            return new(values.Count < limit);
        }
    }
}
