using Microsoft.Extensions.DependencyInjection;
using Zendiator.Generated.App;
using Zendiator;
using Zendiator.DependencyInjection;

var trace = new Probe();
var services = new ServiceCollection();
services.AddSingleton(trace);
services.AddZendiator<App>(c =>
{
    c.Handlers<Read>(DispatchFamily.Stream, typeof(Source));
    c.StreamBefore<Read>(typeof(Validate), typeof(Authorize));
    c.StreamPipeline<Read, int>(Stage.Wrapper<ReadSession, ReadSessionFactory>());
});
await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

var sequence = mediator.StreamAsync(new Read(2));
await using (var cursor = sequence.GetAsyncEnumerator())
{
    Require(trace.Events.Count == 0, "Enumeration opened before its first move.");
    var first = cursor.MoveNextAsync();
    try
    {
        Require(!first.IsCompleted && trace.Events.SequenceEqual(["validate"]), "Before did not suspend ahead of source acquisition.");
        await RejectOverlap(cursor).WaitAsync(TimeSpan.FromSeconds(5));
    }
    finally
    {
        trace.Gate.TrySetResult();
    }
    Require(await first && cursor.Current == 1, "Unexpected first item.");
}
Require(trace.Events.SequenceEqual(["validate", "authorize", "session", "open", "move", "close", "release"]), "Early exit did not release the cursor, then the owned session, exactly once.");
Console.WriteLine("Early exit: " + string.Join(", ", trace.Events));

trace.Events.Clear();
await using (var cursor = mediator.StreamAsync(new Read(-1)).GetAsyncEnumerator())
{
    try
    {
        await cursor.MoveNextAsync();
        throw new Exception("The invalid request was accepted.");
    }
    catch (ArgumentOutOfRangeException error) when (ReferenceEquals(error, trace.Invalid)) { }
}
Require(trace.Events.SequenceEqual(["validate"]), "A failed Before opened the source or acquired its session.");
Console.WriteLine("Validation failure: " + string.Join(", ", trace.Events));

trace.Events.Clear();
using var cancellation = new CancellationTokenSource();
cancellation.Cancel();
await using (var cursor = mediator.StreamAsync(new Read(2)).GetAsyncEnumerator(cancellation.Token))
{
    try
    {
        await cursor.MoveNextAsync();
        throw new Exception("The canceled enumeration moved.");
    }
    catch (OperationCanceledException error) when (error.CancellationToken == cancellation.Token) { }
}
Require(trace.Events.Count == 0, "A canceled enumeration ran user callbacks.");
Console.WriteLine("Canceled before acquisition.");

static async Task RejectOverlap(IAsyncEnumerator<int> cursor)
{
    try
    {
        await cursor.MoveNextAsync();
    }
    catch (InvalidOperationException)
    {
        return;
    }
    throw new Exception("An overlapping move was accepted.");
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

[ZendiatorComposition("beforeLifecycle")]
public sealed class App;
public readonly record struct Read(int Count) : IStreamRequest<int>;

public sealed class Probe
{
    public List<string> Events { get; } = [];
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ArgumentOutOfRangeException Invalid { get; } = new(nameof(Read.Count));
}

public sealed class Validate(Probe trace) : IAsyncStreamBefore<Read>
{
    public ValueTask BeforeAsync(Read request, CancellationToken token)
    {
        trace.Events.Add("validate");
        if (request.Count < 0)
            throw trace.Invalid;
        return new(trace.Gate.Task);
    }
}

public sealed class Authorize(Probe trace) : IAsyncStreamBefore<Read>
{
    public ValueTask BeforeAsync(Read request, CancellationToken token)
    {
        trace.Events.Add("authorize");
        return default;
    }
}

public sealed class ReadSessionFactory(Probe trace) : IOwnedSessionFactory<Read, ReadSession>
{
    public ReadSession Create(Read request, CancellationToken token)
    {
        trace.Events.Add("session");
        return new(trace);
    }
}

public sealed class ReadSession(Probe trace) : IStreamMiddleware<Read, int>, IAsyncDisposable
{
    public ValueTask<IAsyncEnumerator<int>> OpenAsync<TNext>(Read request, TNext next, CancellationToken token)
        where TNext : struct, IStreamUpstream<Read, int> => next.OpenAsync(request, token);

    public ValueTask DisposeAsync()
    {
        trace.Events.Add("release");
        return default;
    }
}

[Handler]
public sealed class Source(Probe trace) : IStreamSourceHandler<Read, int, ReadCursor>
{
    public ValueTask<ReadCursor> OpenAsync(Read request, CancellationToken token)
    {
        trace.Events.Add("open");
        return new(new ReadCursor(trace, request.Count));
    }
}

public sealed class ReadCursor(Probe trace, int count) : IAsyncEnumerator<int>
{
    public int Current { get; private set; }

    public ValueTask<bool> MoveNextAsync()
    {
        trace.Events.Add("move");
        return new(++Current <= count);
    }

    public ValueTask DisposeAsync()
    {
        trace.Events.Add("close");
        return default;
    }
}
