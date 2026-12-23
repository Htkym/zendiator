using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Zendiator.SourceGenerator;
using Generated.Formal;

if (args.Length == 2 && args[1] == "stream")
{
    File.WriteAllText(args[0], JsonSerializer.Serialize(await StreamProbe.Observe()));
    return;
}

var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
var configurations = new List<string>();
var paths = new List<string> { "" };
for (var depth = 1; depth <= 4; depth++)
{
    paths = paths.SelectMany(path => new[] { path + "L", path + "R", path + "S" }).ToList();
    foreach (var path in paths)
        configurations.Add(Configure(path, references));
}

var calls = new List<object>();
var services = new ServiceCollection();
services.AddScoped<Recorder>();
services.AddZendiator<Formal>(static c =>
{
    c.RequestUnion<Choice>();
    c.AddHandler<Handler>();
    c.UseMiddleware<Hook>();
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

static string Configure(string path, MetadataReference[] references)
{
    var sequence = string.Join(" ", path.Select(action => action switch
    {
        'L' => "c.RequestUnion<Left>();",
        'R' => "c.RequestUnion<Right>();",
        _ => "c.ScanHandlers<A>();"
    }));
    var code = $$"""
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Zendiator;
        namespace Consumer;
        public union Left(A, B);
        public union Right(B, A);
        public sealed record A : IRequest<int>;
        public readonly record struct B : IRequest<int>;
        public sealed record C : IRequest<int>;
        [Handler]
        public sealed class Scanned : IRequestHandler<C,int>
        {
            public ValueTask<int> HandleAsync(C request, CancellationToken token) => new(3);
        }
        [Handler]
        public sealed class Both : IRequestHandler<A,int>, IRequestHandler<B,int>
        {
            public ValueTask<int> HandleAsync(A request, CancellationToken token) => new(1);
            public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(2);
        }
        public static class Registration
        {
            public static void Register(IServiceCollection services) => services.AddZendiator(c => { c.AddHandler<Both>(); {{sequence}} });
        }
        """;
    var parse = new CSharpParseOptions(LanguageVersion.CSharp15)
        .WithFeatures([new KeyValuePair<string, string>("InterceptorsNamespaces", "Zendiator.Generated.Interceptors")]);
    var compilation = CSharpCompilation.Create("Consumer", [CSharpSyntaxTree.ParseText(code, parse, "Input.cs")],
        references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    var driver = CSharpGeneratorDriver.Create([new ZendiatorGenerator().AsSourceGenerator()], parseOptions: parse);
    driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
    var mediator = output.Assembly.GetTypeByMetadataName("Zendiator.IZendiator");
    if (diagnostics.Any(d => d.Id == "ZEN2000" && d.GetMessage().Contains("conflicts with an existing registration")))
        return mediator == null ? "rejected" : "partial";
    if (mediator == null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ||
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
        throw new InvalidOperationException(path + ": " + string.Join("\n", diagnostics.Concat(output.GetDiagnostics())));
    var overloads = mediator.GetMembers("SendAsync").OfType<IMethodSymbol>().Select(m => m.Parameters[0].Type.Name).Order(StringComparer.Ordinal);
    return string.Join(",", overloads);
}
[ZendiatorComposition("formal")]
public sealed class Formal;
public union Choice(Letter, Number);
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

[Middleware]
public sealed class Hook(Recorder log)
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
