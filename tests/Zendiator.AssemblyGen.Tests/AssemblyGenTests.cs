using Microsoft.Extensions.DependencyInjection;
using Xunit;
using NativeMediator = global::Zendiator.AssemblyGen.Tests.Generated.AssemblyStreams.IZendiator;

namespace Zendiator.AssemblyGen.Tests;

public sealed class AssemblyGenTests
{
    [Fact]
    public async Task Assembly_scan_dispatches_without_a_handwritten_mediator()
    {
        var services = AssemblyConfig.Services();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(84, await mediator.SendAsync(new Ping(42), TestContext.Current.CancellationToken));
        Assert.Equal(["before", "after"], scope.ServiceProvider.GetRequiredService<Trace>().Events);
    }

    [Fact]
    public async Task Native_stream_uses_explicit_composition_alongside_assembly_Send_registration()
    {
        var services = AssemblyConfig.Services();
        services.AddZendiator<AssemblyStreams>(configuration =>
        {
            configuration.AddHandler<AsmNumbersHandler>();
            configuration.UseMiddleware<AsmStreamTrace>();
        });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<NativeMediator>();
        var items = new List<int>();
        await foreach (var i in mediator.StreamAsync(new AsmNumbers(3), TestContext.Current.CancellationToken))
            items.Add(i);
        Assert.Equal([0, 1, 2], items);
        Assert.Equal(["s-before", "s-after"], scope.ServiceProvider.GetRequiredService<Trace>().Events);
    }
}

[ZendiatorComposition("AssemblyStreams")]
public sealed class AssemblyStreams;
