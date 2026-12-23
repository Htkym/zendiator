using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Probes;
using Scale;
using Zendiator;

var services = new ServiceCollection();
Setup.Register(services);
services.AddZendiator<Checks>(c =>
{
    c.AddHandler<ReadPage>();
    c.UseMiddleware<OffsetPage>();
    c.UseMiddleware<OffsetPage>();
    c.UseMiddleware<OffsetPage>();
    c.UseMiddleware<OffsetPage>();
    c.UseMiddleware<OffsetPage>();
    c.AddHandler<ReadNumber>();
    c.AddHandler<FirstObserver>();
    c.AddHandler<SecondObserver>();
    c.AddOpenMiddleware(typeof(ValueStage<,>));
});
services.AddZendiator<Plain>(c => c.AddHandler<Suspend>());
services.AddZendiator<Hooked>(c =>
{
    c.AddHandler<Suspend>();
    c.UseMiddleware<Hook>();
    c.UseMiddleware<Hook>();
    c.UseMiddleware<Hook>();
    c.UseMiddleware<Hook>();
    c.UseMiddleware<Hook>();
});
services.AddZendiator<Wrapped>(c =>
{
    c.AddHandler<Suspend>();
    c.UseMiddleware<Wrapper>();
    c.UseMiddleware<Wrapper>();
    c.UseMiddleware<Wrapper>();
    c.UseMiddleware<Wrapper>();
    c.UseMiddleware<Wrapper>();
});
services.AddZendiator(c =>
{
    c.AddHandler<ValidateHandler>();
    c.UseMiddleware<Check>();
    c.UseMiddleware<CheckValue>();
    c.AddHandler<InlineHandler>();
    c.UseMiddleware<InlineCheck>();
});
services.AddZendiator<Baseline>(c =>
{
    c.AddHandler<ValidateHandler>();
    c.UseMiddleware<Check>();
});
services.AddZendiator<Measured>(c =>
{
    c.AddHandler<ValidateHandler>();
    c.UseMiddleware<Check>();
    c.UseOpenTelemetry();
});

await using var provider = services.BuildServiceProvider(validateScopes: true);
var plain = provider.GetRequiredService<Probes.Generated.Plain.IZendiator>();
var hooked = provider.GetRequiredService<Probes.Generated.Hooked.IZendiator>();
var wrapped = provider.GetRequiredService<Probes.Generated.Wrapped.IZendiator>();
var mediator = provider.GetRequiredService<IZendiator>();
var baseline = provider.GetRequiredService<Probes.Generated.Baseline.IZendiator>();
var traced = provider.GetRequiredService<Probes.Generated.Measured.IZendiator>();
var large = provider.GetRequiredService<Scale.Generated.Large.IZendiator>();
var pause = new Request(31);
var failed = new Validation(-1);
var value = new Validation(42);
var inline = new ValidateInline(42);
var last = new Message150(-108);
var cases = new (string Name, Func<ValueTask<int>> Send, int Expected)[]
{
    ("yield-direct", () => plain.SendAsync(pause), 32),
    ("yield-hooks", () => hooked.SendAsync(pause), 42),
    ("yield-wrappers", () => wrapped.SendAsync(pause), 42)
};
if (args.Contains("--allocations"))
{
    Console.WriteLine("Case,Count,Checksum,TotalBytes");
    new AllocationChecks().Verify(provider.GetRequiredService<Probes.Generated.Checks.IZendiator>(), cases);
    return;
}
var sync = new (string Name, Func<int> Run, int Count)[]
{
    ("scope-only", () =>
    {
        using var scope = provider.CreateAsyncScope();
        return 42;
    }, 100_000),
    ("scope-send", () =>
    {
        using var scope = provider.CreateAsyncScope();
        var active = scope.ServiceProvider.GetRequiredService<Scale.Generated.Large.IZendiator>();
        if (active != large)
            throw new InvalidOperationException("Stateless mediator changed across scopes.");
        return active.SendAsync(last).Result;
    }, 100_000),
    ("scope-handler", () =>
    {
        using var scope = provider.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<ScopedHandler150>().HandleAsync(last, default).Result;
    }, 100_000),
    ("scope-mediator", () =>
    {
        using var scope = provider.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<Scale.Generated.Scoped.IZendiator>().SendAsync(last).Result;
    }, 100_000),
    ("union-reference", () => mediator.SendAsync(failed).Result.Value is Rejected { Reason: -1 } ? 42 : 0, 2_000_000),
    ("union-struct", () => mediator.SendAsync(value).Result.Value is ValueError { Reason: 42 } ? 42 : 0, 1_000_000),
    ("union-inline", () => mediator.SendAsync(inline).Result is ValueError { Reason: 42 } ? 42 : 0, 5_000_000)
};
const int repetitions = 500_000;
var telemetry = new (string Name, Func<int> Run)[]
{
    ("telemetry-absent", () =>
    {
        var sum = 0;
        for (var i = 0; i < repetitions; i++)
            sum += baseline.SendAsync(failed).Result.Value is Rejected { Reason: -1 } ? 42 : 0;
        return sum;
    }),
    ("telemetry-disabled", () =>
    {
        var sum = 0;
        for (var i = 0; i < repetitions; i++)
            sum += traced.SendAsync(failed).Result.Value is Rejected { Reason: -1 } ? 42 : 0;
        return sum;
    })
};
var measurements = new List<(string Case, int Round, int Count, double Time, long Bytes)>();
for (var round = -4; round < 8; round++)
{
    foreach (var (name, run, count) in sync)
    {
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        var check = 0;
        for (var i = 0; i < count; i++)
            check += run();
        var duration = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        if (check != count * 42)
            throw new InvalidOperationException(name);
        if (round >= 0)
            measurements.Add((name, round, count, duration.TotalNanoseconds / count, bytes));
    }
    Array.Reverse(sync);
    const int pairs = 32;
    for (var pair = 0; pair < pairs; pair++)
    {
        foreach (var (name, run) in telemetry)
        {
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            var check = run();
            var duration = Stopwatch.GetElapsedTime(start);
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (check != repetitions * 42)
                throw new InvalidOperationException(name);
            if (round >= 0)
                measurements.Add((name, round * pairs + pair, repetitions, duration.TotalNanoseconds / repetitions, bytes));
        }
        Array.Reverse(telemetry);
    }
    foreach (var (name, send, expected) in cases)
    {
        const int count = 50_000;
        var bytes = GC.GetTotalAllocatedBytes(true);
        var start = Stopwatch.GetTimestamp();
        var check = 0;
        for (var i = 0; i < count; i++)
            check += await send().ConfigureAwait(false);
        var duration = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetTotalAllocatedBytes(true) - bytes;
        if (check != count * expected)
            throw new InvalidOperationException(name);
        if (round >= 0)
            measurements.Add((name, round, count, duration.TotalNanoseconds / count, bytes));
    }
    Array.Reverse(cases);
}
if (measurements.Any(row => row.Bytes != 0 && row.Case is "union-reference" or "union-inline" or "telemetry-absent" or "telemetry-disabled"))
    throw new InvalidOperationException("A non-boxing validation route allocated memory.");
foreach (var group in measurements.Where(row => row.Case.StartsWith("scope-", StringComparison.Ordinal)).GroupBy(row => row.Round))
{
    var allocation = group.ToDictionary(row => row.Case, row => (double)row.Bytes / row.Count);
    if (allocation["scope-send"] != allocation["scope-only"] || allocation["scope-send"] > 128 ||
        allocation["scope-mediator"] - allocation["scope-handler"] > 64)
        throw new InvalidOperationException("Scope allocation exceeded the 151-route budget.");
}
Console.WriteLine("Case,Round,Count,MeanNs,TotalBytes,BytesPerOp");
foreach (var row in measurements)
    Console.WriteLine(FormattableString.Invariant($"{row.Case},{row.Round},{row.Count},{row.Time:F4},{row.Bytes},{(double)row.Bytes / row.Count:F6}"));
