using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Z = Zendiator;

namespace Competitive;

[ZendiatorComposition("structUpstreamStreams")]
public sealed class BenchmarkStructUpstreamStreams;

internal static class StructUpstreamRegistration
{
    internal static ServiceProvider Create()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddZendiator<BenchmarkStructUpstreamStreams>(c =>
        {
            c.AddHandler<CursorStream0>();
            c.AddHandler<CursorStream5>();
            c.AddHandler<CursorRelay5>();
            c.UseMiddleware<CanonicalBefore1>(when: static r => r.IsAssignableTo<ILevel1>());
            c.UseMiddleware<CanonicalBefore2>(when: static r => r.IsAssignableTo<ILevel2>());
            c.UseMiddleware<CanonicalBefore3>(when: static r => r.IsAssignableTo<ILevel3>());
            c.UseMiddleware<CanonicalBefore4>(when: static r => r.IsAssignableTo<ILevel4>());
            c.UseMiddleware<CanonicalBefore5>(when: static r => r.IsAssignableTo<ILevel5>());
            c.UseMiddleware<RelayBefore1>(when: static r => r.IsAssignableTo<IRelayLevel1>());
            c.UseMiddleware<RelayBefore2>(when: static r => r.IsAssignableTo<IRelayLevel2>());
            c.UseMiddleware<RelayBefore3>(when: static r => r.IsAssignableTo<IRelayLevel3>());
            c.UseMiddleware<RelayBefore4>(when: static r => r.IsAssignableTo<IRelayLevel4>());
            c.UseMiddleware<RelayBefore5>(when: static r => r.IsAssignableTo<IRelayLevel5>());
        });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}

[Z.Handler]
public sealed class CursorStream0 : IStreamSourceHandler<Stream0, int, WorkStreamCursor>
{
    public ValueTask<WorkStreamCursor> OpenAsync(Stream0 request, CancellationToken token)
        => new(new WorkStreamCursor(request.Count, request.Asynchronous, request.Probe, token));
}

[Z.Handler]
public sealed class CursorStream5 : IStreamSourceHandler<Stream5, int, WorkStreamCursor>
{
    public ValueTask<WorkStreamCursor> OpenAsync(Stream5 request, CancellationToken token)
        => new(new WorkStreamCursor(request.Count, request.Asynchronous, request.Probe, token));
}

[Z.Handler]
public sealed class CursorRelay5 : IStreamSourceHandler<Relay5, int, WorkStreamCursor>
{
    public ValueTask<WorkStreamCursor> OpenAsync(Relay5 request, CancellationToken token)
        => new(new WorkStreamCursor(request.Count, request.Asynchronous, request.Probe, token));
}

[MemoryDiagnoser]
public class ZendiatorStructUpstreamStream0
{
    private ServiceProvider provider = null!;
    private IServiceScope scope = null!;
    private Competitive.Generated.BenchmarkStructUpstreamStreams.IZendiator entry = null!;
    private Stream0 request = null!;
    private readonly StreamBenchmarkSink typedSink = new();
    [Params(0, 1, 16, 1024)]
    public int Count
    {
        get; set;
    }
    [Params(false, true)]
    public bool Asynchronous
    {
        get; set;
    }
    [GlobalSetup]
    public void Setup()
    {
        provider = StructUpstreamRegistration.Create();
        scope = provider.CreateScope();
        entry = scope.ServiceProvider.GetRequiredService<Competitive.Generated.BenchmarkStructUpstreamStreams.IZendiator>();
        request = new(Count, Asynchronous);
        ChildEvidence.Record("ZendiatorStructUpstreamStream0", "Default");
    }
    [GlobalCleanup]
    public void Cleanup()
    {
        scope.Dispose();
        provider.Dispose();
    }
    public Z.Streaming.PooledStream<Stream0, int> Invoke(Stream0 r, CancellationToken t = default) => entry.StreamAsync(r, t);
    public ValueTask InvokeTyped<TSink>(Stream0 r, TSink sink, CancellationToken t = default) where TSink : Z.IStreamSink<int> => entry.StreamSource(r, t).ConsumeAsync(sink);
    [Benchmark]
    public async ValueTask<int> FullTyped()
    {
        typedSink.Reset(false);
        await InvokeTyped(request, typedSink).ConfigureAwait(false);
        return typedSink.Sum;
    }
    [Benchmark]
    public async ValueTask<int> EarlyBreakTyped()
    {
        typedSink.Reset(true);
        await InvokeTyped(request, typedSink).ConfigureAwait(false);
        return typedSink.First;
    }
    [Benchmark] public IAsyncEnumerable<int> Creation() => Invoke(request);
    [Benchmark, AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> Full()
    {
        int sum = 0;
        await foreach (var item in Invoke(request).ConfigureAwait(false))
            sum += item;
        return sum;
    }
    [Benchmark]
    public async ValueTask<bool> First()
    {
        await using var e = Invoke(request).GetAsyncEnumerator();
        return await e.MoveNextAsync();
    }
    [Benchmark, AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> EarlyBreak()
    {
        await foreach (var item in Invoke(request).ConfigureAwait(false))
            return item;
        return -1;
    }
    [Benchmark]
    public async ValueTask<bool> Cancellation()
    {
        using var cts = new CancellationTokenSource();
        await using var e = Invoke(request, cts.Token).GetAsyncEnumerator();
        await e.MoveNextAsync();
        cts.Cancel();
        try
        {
            await e.MoveNextAsync();
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }
}

[MemoryDiagnoser]
public class ZendiatorStructUpstreamStream5
{
    private ServiceProvider provider = null!;
    private IServiceScope scope = null!;
    private Competitive.Generated.BenchmarkStructUpstreamStreams.IZendiator entry = null!;
    private Stream5 request = null!;
    private readonly StreamBenchmarkSink typedSink = new();
    [Params(0, 1, 16, 1024)]
    public int Count
    {
        get; set;
    }
    [Params(false, true)]
    public bool Asynchronous
    {
        get; set;
    }
    [GlobalSetup]
    public void Setup()
    {
        provider = StructUpstreamRegistration.Create();
        scope = provider.CreateScope();
        entry = scope.ServiceProvider.GetRequiredService<Competitive.Generated.BenchmarkStructUpstreamStreams.IZendiator>();
        request = new(Count, Asynchronous);
        ChildEvidence.Record("ZendiatorStructUpstreamStream5", "Default");
    }
    [GlobalCleanup]
    public void Cleanup()
    {
        scope.Dispose();
        provider.Dispose();
    }
    public Z.Streaming.PooledStream<Stream5, int> Invoke(Stream5 r, CancellationToken t = default) => entry.StreamAsync(r, t);
    public ValueTask InvokeTyped<TSink>(Stream5 r, TSink sink, CancellationToken t = default) where TSink : Z.IStreamSink<int> => entry.StreamSource(r, t).ConsumeAsync(sink);
    [Benchmark]
    public async ValueTask<int> FullTyped()
    {
        typedSink.Reset(false);
        await InvokeTyped(request, typedSink).ConfigureAwait(false);
        return typedSink.Sum;
    }
    [Benchmark]
    public async ValueTask<int> EarlyBreakTyped()
    {
        typedSink.Reset(true);
        await InvokeTyped(request, typedSink).ConfigureAwait(false);
        return typedSink.First;
    }
    [Benchmark] public IAsyncEnumerable<int> Creation() => Invoke(request);
    [Benchmark, AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> Full()
    {
        int sum = 0;
        await foreach (var item in Invoke(request).ConfigureAwait(false))
            sum += item;
        return sum;
    }
    [Benchmark]
    public async ValueTask<bool> First()
    {
        await using var e = Invoke(request).GetAsyncEnumerator();
        return await e.MoveNextAsync();
    }
    [Benchmark, AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> EarlyBreak()
    {
        await foreach (var item in Invoke(request).ConfigureAwait(false))
            return item;
        return -1;
    }
    [Benchmark]
    public async ValueTask<bool> Cancellation()
    {
        using var cts = new CancellationTokenSource();
        await using var e = Invoke(request, cts.Token).GetAsyncEnumerator();
        await e.MoveNextAsync();
        cts.Cancel();
        try
        {
            await e.MoveNextAsync();
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }
}

[MemoryDiagnoser]
public class ZendiatorStructUpstreamRelay5
{
    private ServiceProvider provider = null!;
    private IServiceScope scope = null!;
    private Competitive.Generated.BenchmarkStructUpstreamStreams.IZendiator entry = null!;
    private Relay5 request = null!;
    private readonly StreamBenchmarkSink typedSink = new();
    [Params(0, 1, 16, 1024)]
    public int Count
    {
        get; set;
    }
    [Params(false, true)]
    public bool Asynchronous
    {
        get; set;
    }
    [GlobalSetup]
    public void Setup()
    {
        provider = StructUpstreamRegistration.Create();
        scope = provider.CreateScope();
        entry = scope.ServiceProvider.GetRequiredService<Competitive.Generated.BenchmarkStructUpstreamStreams.IZendiator>();
        request = new(Count, Asynchronous);
        ChildEvidence.Record("ZendiatorStructUpstreamRelay5", "Default");
    }
    [GlobalCleanup]
    public void Cleanup()
    {
        scope.Dispose();
        provider.Dispose();
    }
    public Z.Streaming.PooledStream<Relay5, int> Invoke(Relay5 r, CancellationToken t = default) => entry.StreamAsync(r, t);
    public ValueTask InvokeTyped<TSink>(Relay5 r, TSink sink, CancellationToken t = default) where TSink : Z.IStreamSink<int> => entry.StreamSource(r, t).ConsumeAsync(sink);
    [Benchmark]
    public async ValueTask<int> FullTyped()
    {
        typedSink.Reset(false);
        await InvokeTyped(request, typedSink).ConfigureAwait(false);
        return typedSink.Sum;
    }
    [Benchmark]
    public async ValueTask<int> EarlyBreakTyped()
    {
        typedSink.Reset(true);
        await InvokeTyped(request, typedSink).ConfigureAwait(false);
        return typedSink.First;
    }
    [Benchmark] public IAsyncEnumerable<int> Creation() => Invoke(request);
    [Benchmark, AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> Full()
    {
        int sum = 0;
        await foreach (var item in Invoke(request).ConfigureAwait(false))
            sum += item;
        return sum;
    }
    [Benchmark]
    public async ValueTask<bool> First()
    {
        await using var e = Invoke(request).GetAsyncEnumerator();
        return await e.MoveNextAsync();
    }
    [Benchmark, AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> EarlyBreak()
    {
        await foreach (var item in Invoke(request).ConfigureAwait(false))
            return item;
        return -1;
    }
    [Benchmark]
    public async ValueTask<bool> Cancellation()
    {
        using var cts = new CancellationTokenSource();
        await using var e = Invoke(request, cts.Token).GetAsyncEnumerator();
        await e.MoveNextAsync();
        cts.Cancel();
        try
        {
            await e.MoveNextAsync();
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }
}
