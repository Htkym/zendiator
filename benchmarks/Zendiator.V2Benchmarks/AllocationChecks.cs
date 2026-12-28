using System.Runtime.CompilerServices;
using Zendiator;

namespace Probes;

public sealed class Checks;
public readonly record struct Page(int Count, int Offset = 0) : IStreamRequest<int>;
public readonly record struct Number(int Value) : ISyncRequest<int>;

[Notification(Strategy = PublishStrategy.ParallelWhenAll)]
public sealed class Pulse : INotification
{
    public int Count;
}

[Handler]
public sealed class FirstObserver : INotificationHandler<Pulse>
{
    public ValueTask HandleAsync(Pulse notification, CancellationToken token)
    {
        notification.Count++;
        return default;
    }
}

[Handler]
public sealed class SecondObserver : INotificationHandler<Pulse>
{
    public ValueTask HandleAsync(Pulse notification, CancellationToken token)
    {
        notification.Count += 2;
        return default;
    }
}

[Handler]
public sealed class ReadNumber : ISyncRequestHandler<Number, int>
{
    public int Handle(Number request, CancellationToken token) => request.Value;
}

[Middleware]
public sealed class ValueStage<TRequest, TResult> where TRequest : struct, ISyncRequest<TResult>
{
    public TResult After(TRequest request, TResult result) => result;
}

[Middleware]
public sealed class OffsetPage
{
    public Page Before(Page request) => request with { Offset = request.Offset + 1 };
}

[Handler]
public sealed class ReadPage : IStreamHandler<Page, int>
{
    public async IAsyncEnumerable<int> Handle(Page request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < request.Count; ++i)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return i + request.Offset;
        }
    }
}

internal sealed class AllocationChecks : SynchronizationContext
{
    private SendOrPostCallback? _continuation;
    private object? _state;

    public override void Post(SendOrPostCallback callback, object? state)
    {
        if (_continuation != null)
            throw new InvalidOperationException("Concurrent work in the allocation check.");
        _continuation = callback;
        _state = state;
    }

    private T Resume<T>(ValueTask<T> task)
    {
        SetSynchronizationContext(null);
        if (task.IsCompleted || _continuation is not { } resume)
            throw new InvalidOperationException("The request did not suspend on the test context.");
        _continuation = null;
        resume(_state);
        _state = null;
        if (!task.IsCompleted)
            throw new InvalidOperationException("The request escaped the test thread.");
        return task.GetAwaiter().GetResult();
    }

    private int Send(Func<ValueTask<int>> send)
    {
        SetSynchronizationContext(this);
        return Resume(send());
    }

    private int Read(Generated.Checks.IZendiator mediator, CancellationToken api, CancellationToken enumeration, bool early)
    {
        var count = early ? 16 : 1024;
        var cursor = mediator.StreamAsync(new Page(count), api).WithCancellation(enumeration).GetAsyncEnumerator();
        var sum = 0;
        try
        {
            for (var i = 0; i < count; i++)
            {
                SetSynchronizationContext(this);
                if (!Resume(cursor.MoveNextAsync()))
                    throw new InvalidOperationException("Unexpected EOF.");
                sum += cursor.Current + 1;
                if (early)
                    return sum;
            }
            if (cursor.MoveNextAsync().Result)
                throw new InvalidOperationException("Missing EOF.");
        }
        finally
        {
            cursor.DisposeAsync().GetAwaiter().GetResult();
        }
        return sum;
    }

    public void Verify(Generated.Checks.IZendiator mediator, (string Name, Func<ValueTask<int>> Send, int Expected)[] cases)
    {
        var original = Current;
        try
        {
            using var api = new CancellationTokenSource();
            using var enumeration = new CancellationTokenSource();
            foreach (var t in cases)
                Measure(t.Name, () => Send(t.Send), t.Expected);
            Measure("value-open-generic", () => mediator.Send(new Number(42)), 42);
            var pulse = new Pulse();
            Measure("parallel-sync", () =>
            {
                pulse.Count = 0;
                mediator.PublishAsync(pulse).GetAwaiter().GetResult();
                return pulse.Count;
            }, 3);
            Measure("stream-full-dual", () => Read(mediator, api.Token, enumeration.Token, false), 529_920);
            Measure("stream-early-dual", () => Read(mediator, api.Token, enumeration.Token, true), 6);
        }
        finally
        {
            SetSynchronizationContext(original);
        }
    }

    private static void Measure(string name, Func<int> run, int expected)
    {
        const int count = 10_000;
        static long Execute(Func<int> action)
        {
            long result = 0;
            for (var i = 0; i < count; ++i)
                result += action();
            return result;
        }

        var warmup = Execute(run);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var sum = Execute(run);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Console.WriteLine($"{name},{count},{sum},{bytes}");
        if (sum != (long)expected * count || warmup != sum || bytes != 0)
            throw new InvalidOperationException($"Unexpected result or allocation in {name}.");
    }
}
