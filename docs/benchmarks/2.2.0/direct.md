# Reproduce the direct call and stream comparison

[Measurements by process](direct.json) · [Six-library comparison](../../../benchmarks/README.md) · [README tables](../../../README.md#net-mediator-benchmarks)

The direct call and the generated route use the same [response handler](../../../benchmarks/UnionComparison/Messages.cs). Both verify the number of handler invocations and the sum of successful return values. The handwritten stream wraps the same source in five asynchronous iterators. Each adds one to every item. The generated path uses five middleware stages. Each enumeration must yield 1,024 items and a sum of 528,896.

## Run the controls

Use a disposable copy of the 2.2.0 checkout with the .NET 11 SDK and runtimes 10.0.16 and 11.0.1. Make these changes under [Zendiator.V21Benchmarks](../../../benchmarks/Zendiator.V21Benchmarks).

1. Copy [Messages.cs](../../../benchmarks/UnionComparison/Messages.cs) into that directory. Save the C# block below as `ManualChecks.cs`.
2. In [Program.cs](../../../benchmarks/Zendiator.V21Benchmarks/Program.cs), insert `GeneratedUnionChecks.Run(measurements);` and then `ManualChecks.Run(measurements);` immediately after `IncrementalEdits(measurements);`.
3. Change the .NET 11 `RuntimeFrameworkVersion` in the benchmark project from `11.0.0` to `11.0.1`. Run these commands from the repository root for each runtime. Set `$target` to `net11.0` for the second run. On Windows the fixture pins the process to logical processors 0–3.

```powershell
$project = 'benchmarks/Zendiator.V21Benchmarks/Zendiator.V21Benchmarks.csproj'
$target = 'net10.0'
dotnet build $project -c Release -f $target
dotnet run --project $project -c Release -f $target --no-build -- --validate-only
dotnet run --project $project -c Release -f $target --no-build
```

To build the control, set `-p:ZendiatorRoot=<path-to-v2.1.0>` on the build command in a separate copy of the same fixture. Keep both builds on the same runtime and verify the counts and checksums before timing.

## Read the data

The [data file](direct.json) contains the nine README workloads per runtime. Each fresh process warmed each workload eight times before recording one batch. The two series of six pairs used the same binaries. The first series ran the builds from separate directories. The second ran both from the same path. Each pair alternated which build ran first. Other work was running on the host.

Divide each batch's elapsed ticks by the timer frequency and operation count, then multiply by one billion to get nanoseconds per operation. Divide total bytes by the operation count to get managed bytes per operation. The README reports the candidate's median and inclusive quartiles across all twelve samples. The candidate preceded a generator discovery change and editor fixes. The final generated benchmark and runtime method bodies matched the baseline IL in this fixture.

## ManualChecks.cs

```csharp
using Microsoft.Extensions.DependencyInjection;
using Probes21;
using Zendiator;
using UnionComparison;

internal static class ManualChecks
{
    internal static void Run(Measurements measurements)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ResponseHandler>();
        services.AddZendiator<App>(c => c.AddHandler<ResponseHandler>());
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<UnionComparison.Generated.App.IZendiator>();
        var handler = provider.GetRequiredService<ResponseHandler>();
        foreach (var direct in new[] { true, false })
        {
            measurements.Run(direct ? "response-direct" : "response-send", 1_000_000, 42, n =>
            {
                long sum = 0;
                var calls = handler.Calls;
                for (var i = 0; i < n; i++)
                {
                    var request = new ResponseRequest(41 + 2 * (i & 1), true);
                    var value = direct ? handler.HandleAsync(request, default) : mediator.SendAsync(request);
                    sum += ((SuccessResponse)value.Result.Value!).Value;
                }
                return handler.Calls - calls == n ? sum : throw new InvalidOperationException();
            });
        }
        var rows = new Rows();
        var page = new Page(1024, false);
        measurements.Run("manual-5-sync", 8192, page.Count * (page.Count - 1L) / 2 + 5 * page.Count, n => Enumerate(n).GetAwaiter().GetResult());
        async ValueTask<long> Enumerate(int n)
        {
            long sum = 0;
            for (var i = 0; i < n; i++)
            {
                var count = 0;
                var source = rows.Handle(page, default);
                for (var j = 0; j < 5; j++)
                    source = Map(source);
                await foreach (var item in source.ConfigureAwait(false))
                {
                    sum += item;
                    count++;
                }
                if (count != page.Count) throw new InvalidOperationException();
            }
            return sum;
        }
    }
    private static async IAsyncEnumerable<int> Map(IAsyncEnumerable<int> source)
    {
        await foreach (var value in source.ConfigureAwait(false))
            yield return value + 1;
    }
}
```
