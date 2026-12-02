using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.DependencyInjection;
using Zendiator.Generated.Formal;

if (args.Length == 2 && args[1] == "stream")
{
    File.WriteAllText(args[0], JsonSerializer.Serialize(await StreamProbe.Observe()));
    return;
}

var configurations = new List<string>();
var paths = new List<string> { "" };
for (var depth = 1; depth <= 4; depth++)
{
    paths = paths.SelectMany(path => new[] { path + "L", path + "R", path + "S" }).ToList();
    foreach (var path in paths)
        configurations.Add(Configure(path));
}

var calls = new List<object>();
var services = new ServiceCollection();
services.AddScoped<Recorder>();
services.AddZendiator<Formal>(static c =>
{
    c.RequestUnion<Choice>();
    c.Handlers<Letter>(DispatchFamily.SendAsync, typeof(Handler));
    c.Handlers<Number>(DispatchFamily.SendAsync, typeof(Handler));
    c.Pipeline<Letter>(DispatchFamily.SendAsync, Stage.Hook<Hook>());
    c.Pipeline<Number>(DispatchFamily.SendAsync, Stage.Hook<Hook>());
});
await using var provider = services.BuildServiceProvider();
foreach (var form in new[] { "empty", "letter", "number" })
    foreach (var tokenKind in new[] { "none", "live", "cancelled" })
        foreach (var mode in new[] { "success", "fault", "deferred", "deferredFault" })
        {
            await using var scope = provider.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
            var log = scope.ServiceProvider.GetRequiredService<Recorder>();
            using var source = new CancellationTokenSource();
            if (tokenKind == "cancelled")
                source.Cancel();
            log.Expected = tokenKind == "none" ? default : source.Token;
            log.Mode = mode;
            Choice request = form switch
            {
                "letter" => new Letter(10),
                "number" => new Number(0),
                _ => default(Choice)
            };
            var pending = false;
            string outcome;
            try
            {
                var operation = mediator.SendAsync(request, log.Expected);
                pending = !operation.IsCompleted;
                log.Finish();
                outcome = (await operation).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (ArgumentException error) when (error.ParamName == "request")
            {
                outcome = "invalid";
            }
            catch (OperationCanceledException error) when (error.CancellationToken == log.Expected)
            {
                outcome = "cancelled";
            }
            catch (Exception error) when (ReferenceEquals(error, log.Error))
            {
                outcome = "handlerFault";
            }
            calls.Add(new
            {
                form,
                tokenKind,
                mode,
                events = log.Events,
                pending,
                outcome
            });
        }

File.WriteAllText(args[0], JsonSerializer.Serialize(new { configurations, calls }));

static string Configure(string path)
{
    var config = new ZendiatorConfiguration();
    var last = "";
    foreach (var action in path)
    {
        try
        {
            switch (action)
            {
                case 'L':
                    config.RequestUnion<Choice>();
                    last = "added";
                    break;
                case 'R':
                    config.RequestUnion<OtherChoice>();
                    last = "added";
                    break;
                case 'S':
                    last = config.Snapshot().GetFingerprint();
                    break;
            }
        }
        catch (InvalidOperationException)
        {
            last = "rejected";
        }
    }
    return last;
}

[ZendiatorComposition("formal")]
public sealed class Formal;
public union Choice(Letter, Number);
public union OtherChoice(Letter, Number);
public sealed record Letter(int Value) : IRequest<int>;
public readonly record struct Number(int Value) : IRequest<int>;

public sealed class Recorder
{
    public List<string> Events { get; } = [];
    public CancellationToken Expected
    {
        get; set;
    }
    public string Mode { get; set; } = "";
    public Exception Error { get; } = new InvalidOperationException("handler fault");
    private readonly TaskCompletionSource<int> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int result;

    public void Observe(string name, CancellationToken actual) => Events.Add(actual == Expected ? name : "wrongToken");

    public ValueTask<int> Handle(string name, int value, CancellationToken actual)
    {
        Observe(name, actual);
        result = value;
        return Mode switch
        {
            "success" => new(value),
            "fault" => ValueTask.FromException<int>(Error),
            _ => new(completion.Task)
        };
    }

    public void Finish()
    {
        if (Mode == "deferredFault")
            completion.SetException(Error);
        else if (Mode == "deferred")
            completion.SetResult(result);
    }
}

public sealed class Hook(Recorder log) : ISendRequestTransform<Letter>, ISendRequestTransform<Number>
{
    public Letter Before(Letter value, CancellationToken token)
    {
        log.Observe("letterHook", token);
        return value with
        {
            Value = value.Value + 1
        };
    }

    public Number Before(Number value, CancellationToken token)
    {
        log.Observe("numberHook", token);
        return value with
        {
            Value = value.Value + 2
        };
    }
}

[Handler]
public sealed class Handler(Recorder log) : IRequestHandler<Letter, int>, IRequestHandler<Number, int>
{
    public ValueTask<int> HandleAsync(Letter value, CancellationToken token) => log.Handle("letterHandler", value.Value, token);
    public ValueTask<int> HandleAsync(Number value, CancellationToken token) => log.Handle("numberHandler", value.Value, token);
}
