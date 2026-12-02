using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.DependencyInjection;
using StreamMediator = Zendiator.Generated.StreamApp.IZendiator;

public static class StreamProbe
{
    public static async Task<List<object>> Observe()
    {
        var services = new ServiceCollection();
        services.AddZendiator<StreamApp>(static c =>
        {
            c.Handlers<StreamItems>(DispatchFamily.Stream, typeof(StreamHandler));
            c.StreamPipeline<StreamItems, int>(Stage.Wrapper<PassStage<long>>(), Stage.Wrapper<PassStage<int>>(),
                Stage.Wrapper<PassStage<short>>(), Stage.Wrapper<PassStage<byte>>(), Stage.Wrapper<OuterStage, OuterFactory>());
        });
        await using var provider = services.BuildServiceProvider();
        var observations = new List<object>();
        foreach (var api in new[] { "enumeration", "sink" })
            foreach (var flow in new[] { "cold", "preCancelled", "empty", "early", "full", "openFault", "moveFault", "cancelNext", "cancelMove", "cancelStop" })
                foreach (var delayed in new[] { false, true })
                    foreach (var cleanupFault in new[] { false, true })
                    {
                        await using var scope = provider.CreateAsyncScope();
                        var mediator = scope.ServiceProvider.GetRequiredService<StreamMediator>();
                        using var cancel = new CancellationTokenSource();
                        var trace = new StreamTrace(flow, delayed, cleanupFault, cancel);
                        if (flow == "preCancelled")
                            cancel.Cancel();
                        var request = new StreamItems(trace);
                        var task = api == "enumeration" ? Enumerate(mediator, request) : Consume(mediator, request);
                        var pending = !task.IsCompleted;
                        trace.Gate.SetResult();
                        var outcome = await task.WaitAsync(TimeSpan.FromSeconds(10));
                        observations.Add(new
                        {
                            api,
                            flow,
                            delayed,
                            cleanupFault,
                            pending,
                            outcome,
                            repeat = trace.Repeat,
                            events = trace.Events
                        });
                    }
        return observations;
    }

    private static async Task<string> Enumerate(StreamMediator mediator, StreamItems request)
    {
        var trace = request.Trace;
        var cursor = mediator.StreamAsync(request, trace.Cancel.Token).GetAsyncEnumerator();
        trace.Events.Add("ready");
        var outcome = "ok";
        try
        {
            if (trace.Flow != "cold")
            {
                while (await cursor.MoveNextAsync())
                    if (!trace.Accept(cursor.Current))
                        break;
            }
        }
        catch (Exception e)
        {
            outcome = trace.Describe(e);
        }
        try
        {
            await cursor.DisposeAsync();
        }
        catch (Exception e)
        {
            outcome = trace.Describe(e);
        }
        trace.Events.Add("again");
        try
        {
            await cursor.DisposeAsync();
            trace.Repeat = "ok";
        }
        catch (Exception e)
        {
            trace.Repeat = trace.Describe(e);
        }
        return outcome;
    }

    private static async Task<string> Consume(StreamMediator mediator, StreamItems request)
    {
        var trace = request.Trace;
        var source = mediator.StreamSource(request, trace.Cancel.Token);
        trace.Events.Add("ready");
        if (trace.Flow == "cold")
            return "ok";
        try
        {
            await source.ConsumeAsync(new StreamSink(trace));
            return "ok";
        }
        catch (Exception e)
        {
            return trace.Describe(e);
        }
    }
}

[ZendiatorComposition("formalStream")]
public sealed class StreamApp;
public sealed record StreamItems(StreamTrace Trace) : IStreamRequest<int>;

public sealed class StreamTrace(string flow, bool delayed, bool cleanupFault, CancellationTokenSource cancel)
{
    public string Flow => flow;
    public bool Delayed => delayed;
    public bool CleanupFault => cleanupFault;
    public CancellationTokenSource Cancel => cancel;
    public List<string> Events { get; } = [];
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Exception Failure { get; } = new FormatException("upstream fault");
    public Exception CleanupError { get; } = new IOException("upstream cleanup");
    public string Repeat { get; set; } = "na";

    public void Check(CancellationToken token)
    {
        if (token != cancel.Token)
            Events.Add("wrongToken");
    }

    public bool Accept(int item)
    {
        Events.Add(item.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (flow is "cancelNext" or "cancelStop")
            cancel.Cancel();
        return flow is not ("early" or "cancelStop");
    }

    public string Describe(Exception error) =>
        ReferenceEquals(error, Failure) ? "sourceFault" :
        ReferenceEquals(error, CleanupError) ? "cleanupFault" :
        error is OperationCanceledException stopped && stopped.CancellationToken == cancel.Token ? "cancelled" :
        error.GetType().FullName ?? "unknown";
}

public sealed class StreamSink(StreamTrace trace) : IStreamSink<int>
{
    public ValueTask<bool> OnNextAsync(int item, CancellationToken token)
    {
        trace.Check(token);
        return new(trace.Accept(item));
    }
}

public sealed class OuterFactory : IOwnedSessionFactory<StreamItems, OuterStage>
{
    public OuterStage Create(StreamItems request, CancellationToken token)
    {
        request.Trace.Check(token);
        request.Trace.Events.Add("session");
        return new(request.Trace);
    }
}

public sealed class OuterStage(StreamTrace trace) : IStreamMiddleware<StreamItems, int>, IAsyncDisposable
{
    public ValueTask<IAsyncEnumerator<int>> OpenAsync<TNext>(StreamItems request, TNext next, CancellationToken token)
        where TNext : struct, IStreamUpstream<StreamItems, int>
    {
        trace.Check(token);
        trace.Events.Add("outer");
        return next.OpenAsync(request, token);
    }

    public ValueTask DisposeAsync()
    {
        trace.Events.Add("release");
        return default;
    }
}

public sealed class PassStage<T> : IStreamMiddleware<StreamItems, int>
{
    public ValueTask<IAsyncEnumerator<int>> OpenAsync<TNext>(StreamItems request, TNext next, CancellationToken token)
        where TNext : struct, IStreamUpstream<StreamItems, int>
    {
        request.Trace.Check(token);
        request.Trace.Events.Add(typeof(T).Name);
        return next.OpenAsync(request, token);
    }
}

[Handler]
public sealed class StreamHandler : IStreamSourceHandler<StreamItems, int, Leaf>
{
    public ValueTask<Leaf> OpenAsync(StreamItems request, CancellationToken token)
    {
        var trace = request.Trace;
        trace.Check(token);
        trace.Events.Add("open");
        if (trace.Flow == "openFault")
            throw trace.Failure;
        trace.Events.Add("acquire");
        return new(new Leaf(trace, token));
    }
}

public sealed class Leaf(StreamTrace trace, CancellationToken token) : IAsyncEnumerator<int>
{
    private int moves;
    public int Current => moves * 10;

    public async ValueTask<bool> MoveNextAsync()
    {
        trace.Events.Add("move");
        if (++moves == 1 && trace.Delayed)
            await trace.Gate.Task;
        if (trace.Flow == "cancelMove" && moves == 2)
            trace.Cancel.Cancel();
        token.ThrowIfCancellationRequested();
        if (trace.Flow == "moveFault" && moves == 2)
            throw trace.Failure;
        return trace.Flow != "empty" && moves <= 2;
    }

    public ValueTask DisposeAsync()
    {
        trace.Events.Add("close");
        return trace.CleanupFault ? ValueTask.FromException(trace.CleanupError) : default;
    }
}
