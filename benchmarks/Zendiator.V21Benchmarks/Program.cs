using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Probes21;
using Zendiator;
using Zendiator.SourceGenerator;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using Routes = Probes21.Generated;

var validate = args is ["--validate-only"];
using var process = Process.GetCurrentProcess();
if (OperatingSystem.IsWindows())
{
    process.ProcessorAffinity = 0xF;
    if (process.ProcessorAffinity != 0xF)
        throw new InvalidOperationException("Unexpected processor affinity.");
}
var measurements = new Measurements(validate);
#if !BASELINE
if (args is ["--generated-unions"])
{
    GeneratedUnionChecks.Run(measurements);
    WriteResults();
    return;
}
#endif
if (!validate && args.Length != 0)
    throw new ArgumentException("Expected --validate-only or no arguments.");
var services = new ServiceCollection();
Scale.Setup.Register(services);
Inputs.Register(services);
services.AddZendiator<Hot>(c =>
{
    c.AddHandler<Reader>();
    c.UseMiddleware<Hook>();
    c.UseMiddleware<Hook>();
    c.UseMiddleware<Hook>();
});
services.AddZendiator<Fresh>(c =>
{
    c.AddHandler<ScopedReader>();
    c.UseMiddleware<First>();
    c.UseMiddleware<Second>();
    c.UseMiddleware<Third>();
});
services.AddZendiator<Streams>(c =>
{
    c.AddHandler<Rows>();
    c.UseMiddleware<Increment>();
    c.UseMiddleware<Increment>();
    c.UseMiddleware<Increment>();
    c.UseMiddleware<Increment>();
    c.UseMiddleware<Increment>();
});
services.AddZendiator<Both>(c =>
{
    c.AddHandler<Both>();
    c.RequestUnion<Inline>();
});
services.ConfigureHttpJsonOptions(o => o.SerializerOptions.MakeReadOnly());
using var provider = services.BuildServiceProvider(validateScopes: true);
var hot = provider.GetRequiredService<Routes.Hot.IZendiator>();
measurements.Run("hooks-3", 8_000_000, 42, n =>
{
    Hook.Exits = 0;
    long sum = 0;
    for (var i = 0; i < n; i++)
        sum += hot.SendAsync(new Read(34 + 2 * (i & 1))).Result;
    return Hook.Exits == 3 * n ? sum : throw new InvalidOperationException("Hot hook count.");
});
measurements.Run("scope-hooks-3", 200_000, 42, n =>
{
    Hook.Exits = 0;
    long sum = 0;
    for (var i = 0; i < n; i++)
    {
        using var scope = provider.CreateAsyncScope();
        sum += scope.ServiceProvider.GetRequiredService<Routes.Fresh.IZendiator>().SendAsync(new Read(34 + 2 * (i & 1))).Result;
    }
    return Hook.Exits == 3 * n ? sum : throw new InvalidOperationException("Scoped hook count.");
});
var streams = provider.GetRequiredService<Routes.Streams.IZendiator>();
foreach (var suspend in new[] { false, true })
{
    var page = new Page(1024, suspend);
    measurements.Run(suspend ? "stream-5-yield" : "stream-5-sync", suspend ? 128 : 8_192,
        page.Count * (page.Count - 1L) / 2 + 5 * page.Count, n =>
        {
            var batch = Enumerate(n, page);
            return batch.IsCompleted ? batch.GetAwaiter().GetResult() : batch.AsTask().GetAwaiter().GetResult();
        }, suspend);
    var sink = new TotalSink();
    measurements.Run(suspend ? "sink-5-yield" : "sink-5-sync", suspend ? 128 : 8_192,
        page.Count * (page.Count - 1L) / 2 + 5 * page.Count, n =>
        {
            var batch = Consume(n, page, sink);
            return batch.IsCompleted ? batch.GetAwaiter().GetResult() : batch.AsTask().GetAwaiter().GetResult();
        }, suspend);
}
var both = provider.GetRequiredService<Routes.Both.IZendiator>();
Inline[] requests = [new Left(41), new Right(-43)];
measurements.Run("request-union-inline", 16_000_000, 42, n =>
{
    long sum = 0;
    for (var i = 0; i < n; i++)
        sum += both.Send(in requests[i & 1]);
    return sum;
});
var objects = provider.GetRequiredService<Routes.Objects.IZendiator>();
var inputs = Inputs.All;
for (var i = 0; i < inputs.Length; i++)
    if (objects.SendObjectAsync(inputs[i]).Result is not Reply result || result.Code != i * 2 + 1)
        throw new InvalidOperationException($"Object route {i}.");
measurements.Run("send-object-64", 4_000_000, 64, n =>
{
    long sum = 0;
    for (var i = 0; i < n; i++)
        sum += ((Reply)objects.SendObjectAsync(inputs[i & 63]).Result!).Code;
    return sum;
});
var context = new DefaultHttpContext { RequestServices = provider };
var options = provider.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
if (!options.IsReadOnly)
    throw new InvalidOperationException("JSON options must be read-only.");
var expected = options.GetTypeInfo(typeof(Read));
#if BASELINE
var lookup = typeof(ZendiatorHttp).GetMethod("Metadata", BindingFlags.Static | BindingFlags.NonPublic)!
    .MakeGenericMethod(typeof(Read)).CreateDelegate<Func<HttpContext, JsonTypeInfo<Read>>>();
#else
var captured = ZendiatorHttp.ResolveMetadata<Read>(provider);
Func<HttpContext, JsonTypeInfo<Read>> lookup = _ => captured;
#endif
measurements.Run("http-metadata", 2_000_000, 1, n =>
{
    long sum = 0;
    for (var i = 0; i < n; i++)
        if (ReferenceEquals(expected, lookup(context)))
            sum++;
    return sum;
});
ScopeBudget(provider, measurements);
#if !BASELINE
PubSubChecks.Run(measurements);
#endif
IncrementalEdits(measurements);
WriteResults();

void WriteResults() => Console.WriteLine(JsonSerializer.Serialize(new
{
    Runtime = Environment.Version.ToString(),
    OS = RuntimeInformation.OSDescription,
    Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    Affinity = OperatingSystem.IsWindows() ? process.ProcessorAffinity.ToInt64() : 0,
    Version = typeof(ZendiatorConfiguration).Assembly.GetName().Version!.ToString(),
    Frequency = Stopwatch.Frequency,
    ValidateOnly = validate,
    measurements.ScopeDistributions,
    measurements.Warmups,
    Samples = measurements.Samples
}));

async ValueTask<long> Consume(int n, Page page, TotalSink sink)
{
    long sum = 0;
    for (var i = 0; i < n; i++)
    {
        sink.Count = 0;
        sink.Sum = 0;
        await streams.StreamSource(page).ConsumeAsync(sink).ConfigureAwait(false);
        if (sink.Count != page.Count)
            throw new InvalidOperationException("Incomplete sink.");
        sum += sink.Sum;
    }
    return sum;
}

async ValueTask<long> Enumerate(int n, Page page)
{
    long sum = 0;
    for (var i = 0; i < n; i++)
    {
        var count = 0;
        await foreach (var value in streams.StreamAsync(page).ConfigureAwait(false))
        {
            sum += value;
            count++;
        }
        if (count != page.Count)
            throw new InvalidOperationException("Incomplete stream.");
    }
    return sum;
}

static void ScopeBudget(ServiceProvider provider, Measurements measurements)
{
    var request = new Scale.Message150(-108);
    var stateless = provider.GetRequiredService<Scale.Generated.Large.IZendiator>();
    foreach (var name in new[] { "scope-only", "scope-send", "scope-handler", "scope-mediator" })
        measurements.Run(name, 100_000, 42, n =>
        {
            long sum = 0;
            for (var i = 0; i < n; i++)
            {
                using var scope = provider.CreateAsyncScope();
                var sp = scope.ServiceProvider;
                sum += name switch
                {
                    "scope-send" => sp.GetRequiredService<Scale.Generated.Large.IZendiator>() == stateless
                        ? stateless.SendAsync(request).Result : throw new InvalidOperationException("Stateless mediator changed."),
                    "scope-handler" => sp.GetRequiredService<Scale.ScopedHandler150>().HandleAsync(request, default).Result,
                    "scope-mediator" => sp.GetRequiredService<Scale.Generated.Scoped.IZendiator>().SendAsync(request).Result,
                    _ => 42
                };
            }
            return sum;
        });
    if (measurements.ValidateOnly)
        return;
    var handler = new long[100_000];
    var mediator = new long[handler.Length];
    for (var i = 0; i < handler.Length; i++)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        using (var scope = provider.CreateAsyncScope())
            if (scope.ServiceProvider.GetRequiredService<Scale.ScopedHandler150>().HandleAsync(request, default).Result != 42)
                throw new InvalidOperationException();
        handler[i] = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        using (var scope = provider.CreateAsyncScope())
            if (scope.ServiceProvider.GetRequiredService<Scale.Generated.Scoped.IZendiator>().SendAsync(request).Result != 42)
                throw new InvalidOperationException();
        mediator[i] = GC.GetAllocatedBytesForCurrentThread() - before;
    }
    measurements.ScopeDistributions = new
    {
        handler = handler.CountBy(v => v),
        mediator = mediator.CountBy(v => v)
    };
#if !BASELINE
    Array.Sort(handler);
    Array.Sort(mediator);
    var sizes = measurements.Samples.ToDictionary(s => s.Case, s => s.BytesPerOp);
    if (sizes["scope-send"] != sizes["scope-only"] || sizes["scope-send"] > 128 ||
        mediator[99_899] - handler[99_899] > 56 || mediator[50_000] - handler[50_000] > 56 ||
        sizes["scope-mediator"] - sizes["scope-handler"] > 56)
        throw new InvalidOperationException("151-route scope allocation budget exceeded: " + JsonSerializer.Serialize(sizes));
#endif
}

static void IncrementalEdits(Measurements measurements)
{
    var trees = new[] { 1, 2 }.Select(edit => CSharpSyntaxTree.ParseText(string.Join("\n",
        Enumerable.Range(0, 20).Select(i => $"sealed class C{i} : System.IDisposable {{ public int Value => {edit}; public void Dispose() {{ }} }}")),
        path: "Edit.cs")).ToArray();
    var current = 0;
    var compilation = CSharpCompilation.Create("Edits", [trees[current]], [MetadataReference.CreateFromFile(typeof(IDisposable).Assembly.Location)],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    if (compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
        throw new InvalidOperationException("Invalid edit fixture.");
    GeneratorDriver driver = CSharpGeneratorDriver.Create(new ZendiatorGenerator()).RunGenerators(compilation);
    measurements.Run("generator-edit-20", 128, 1, n =>
    {
        long sum = 0;
        for (var i = 0; i < n; i++)
        {
            compilation = compilation.ReplaceSyntaxTree(trees[current], trees[current ^ 1]);
            current ^= 1;
            driver = driver.RunGenerators(compilation);
            var result = driver.GetRunResult();
            if (!result.Diagnostics.IsEmpty || result.Results.Length != 1)
                throw new InvalidOperationException("Unexpected generator result.");
            sum += result.GeneratedTrees.Length;
        }
        return sum;
    });
}

internal sealed class TotalSink : IStreamSink<int>
{
    internal long Sum;
    internal int Count;
    public ValueTask<bool> OnNextAsync(int item, CancellationToken cancellationToken)
    {
        Count++;
        Sum += item;
        return new(true);
    }
}

internal sealed record Sample(string Case, int Count, long Checksum, long ElapsedTicks, long TotalBytes)
{
    public double MeanNs => ElapsedTicks * 1e9 / Stopwatch.Frequency / Count;
    public double BytesPerOp => (double)TotalBytes / Count;
}

internal sealed class Measurements(bool validateOnly)
{
    internal object? ScopeDistributions;
    internal readonly bool ValidateOnly = validateOnly;
    internal readonly List<Sample> Warmups = [];
    internal readonly List<Sample> Samples = [];

    internal void Run(string name, int count, long expected, Func<int, long> run, bool threaded = false)
    {
        if (!ValidateOnly)
            for (var i = 0; i < 8; i++)
                Warmups.Add(Measure(Math.Max(512, count)));
        Samples.Add(Measure(ValidateOnly ? 64 : count));

        Sample Measure(int n)
        {
            var bytes = Allocated();
            var start = Stopwatch.GetTimestamp();
            var sum = run(n);
            var elapsed = Stopwatch.GetTimestamp() - start;
            bytes = Allocated() - bytes;
            if (sum != n * expected)
                throw new InvalidOperationException($"{name}: expected {n * expected}, got {sum}");
            return new(name, n, sum, elapsed, bytes);
        }

        long Allocated() => threaded ? GC.GetTotalAllocatedBytes(true) : GC.GetAllocatedBytesForCurrentThread();
    }
}
