using CsCheck;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Split;

public sealed class SplitTests
{
    public sealed record Read(int Suspensions, int Failure, bool Cancel, List<string> Trace, int Value = 0) : IRequest<int>
    {
        public async ValueTask Visit(int index)
        {
            if ((Suspensions & (1 << index)) != 0)
                await Task.Yield();
            if (Failure == index)
                throw Cancel ? new OperationCanceledException() : new FormatException();
        }
    }

    public sealed class Lease(List<string> trace) : IDisposable
    {
        public void Dispose() => trace.Add("dispose");
    }

    public sealed class Outer
    {
        public static async ValueTask<Lease> BeforeAsync(Read request)
        {
            await request.Visit(0);
            return new(request.Trace);
        }
        public static int After(Read request, int result, Lease state) => result + 1;
        public static void OnError(Read request, Exception error) => request.Trace.Add("outer-error");
        public static void Finally(Read request, Exception? error) => request.Trace.Add("outer-" + request.Value);
    }

    public sealed class Inner
    {
        public static async Task<Read> BeforeAsync(Read request)
        {
            await request.Visit(1);
            return request with
            {
                Value = 1
            };
        }
        public static void OnError(Read request, Exception error) => request.Trace.Add("inner-error");
        public static void Finally(Read request, Exception? error) => request.Trace.Add("inner-" + request.Value);
    }

    [Handler]
    public sealed class Reader : IRequestHandler<Read, int>
    {
        public async ValueTask<int> HandleAsync(Read request, CancellationToken cancellationToken)
        {
            await request.Visit(2);
            return request.Value;
        }
    }

    [Fact]
    public async Task Each_entered_stage_unwinds_once_and_only_acquired_state_is_released()
    {
        var services = new ServiceCollection();
        services.AddZendiator<SplitTests>(c =>
        {
            c.AddHandler<Reader>();
            c.UseMiddleware<Outer>();
            c.UseMiddleware<Inner>();
        });
        await using var provider = services.BuildServiceProvider(true);
        var mediator = provider.GetRequiredService<Generated.SplitTests.IZendiator>();
        await Gen.Select(Gen.Int[0, 7], Gen.Int[0, 3], Gen.Bool)
            .SampleAsync(async (mask, failure, cancel) =>
            {
                var read = new Read(mask, failure, cancel, []);
                var error = await Record.ExceptionAsync(async () =>
                    Assert.Equal(2, await mediator.SendAsync(read, TestContext.Current.CancellationToken)));
                if (failure == 3)
                    Assert.Null(error);
                else
                    Assert.IsType(cancel ? typeof(OperationCanceledException) : typeof(FormatException), error);
                string[] expected = failure switch
                {
                    0 => ["outer-error", "outer-0"],
                    1 => ["inner-error", "inner-0", "outer-error", "outer-0", "dispose"],
                    2 => ["inner-error", "inner-1", "outer-error", "outer-0", "dispose"],
                    _ => ["inner-1", "outer-0", "dispose"]
                };
                Assert.Equal(expected, read.Trace);
            }, iter: 1_000);
    }
}
