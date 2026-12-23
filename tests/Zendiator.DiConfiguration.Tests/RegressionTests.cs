using Microsoft.Extensions.DependencyInjection;
using Xunit;
using NativeMediator = global::Zendiator.DiConfiguration.Tests.Generated.NativeDiStreams.IZendiator;

namespace Zendiator.DiConfiguration.Tests;

[Collection("DI runtime")]
public sealed class RegressionTests
{
    [Fact]
    public async Task Mixed_handler_contracts_dispatch_through_the_correct_implementation()
    {
        using var provider = DiRuntimeTests.CreateServices(dependencyLifetime: ServiceLifetime.Scoped).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<NativeMediator>();
        Assert.Equal(1, await mediator.SendAsync(new MixedFirst(), TestToken));
        Assert.Equal(7, await mediator.SendAsync(new MixedSecond(), TestToken));
        Assert.Equal(7, mediator.Send(new MixedSyncSecond(), TestToken));
        await scope.ServiceProvider.GetRequiredService<IZendiator>().PublishAsync(new MixedNoteSecond(), TestToken);
        Assert.Equal(7, scope.ServiceProvider.GetRequiredService<MixedNotificationHandler>().NotificationResult);
        var items = new List<int>();
        await foreach (var item in mediator.StreamAsync(new MixedStreamSecond(), TestToken))
            items.Add(item);
        Assert.Equal([7], items);
    }

    [Fact]
    public async Task Constructor_constrained_response_keeps_its_behavior()
    {
        NewResponseBehavior<Construct<ConstructedItem>, ConstructedItem>.Calls = 0;
        using var provider = DiRuntimeTests.CreateServices().BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IZendiator>().SendAsync(new Construct<ConstructedItem>(), TestToken));
        Assert.Equal(1, NewResponseBehavior<Construct<ConstructedItem>, ConstructedItem>.Calls);
    }

    [Fact]
    public async Task Closed_generic_configuration_matches_reference_assembly_compilation()
    {
        ClosedBehavior<Add, int>.Calls = 0;
        using var provider = DiRuntimeTests.CreateServices(staticForm: true).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        Assert.Equal(3, await mediator.SendAsync(new Add(1, 2), TestToken));
        Assert.Equal(1, ClosedBehavior<Add, int>.Calls);
        await mediator.PublishAsync(new ClosedNote<int>(), TestToken);
    }

    [Fact]
    public void Generic_sync_void_and_combined_ref_constraints_dispatch()
    {
        using var provider = DiRuntimeTests.CreateServices(dependencyLifetime: ServiceLifetime.Scoped).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
        mediator.Send(new GenericReset<int>(), TestToken);
        Assert.Equal(1, scope.ServiceProvider.GetRequiredService<GenericResetHandler<int>>().Calls);
        mediator.SendAll(new GenericResetAll<int>(), TestToken);
        Assert.Equal(1, scope.ServiceProvider.GetRequiredService<GenericResetAllHandler<int>>().Calls);
        Assert.Equal(17, mediator.Send(new ConstrainedBox<Span<byte>>(), TestToken));
    }
}
