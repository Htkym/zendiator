using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;
using Left = Streams.StreamUnionTests.Left;
using Right = Streams.StreamUnionTests.Right;
using Both = Streams.StreamUnionTests.Both;

namespace Streams;

[InlineUnion<Left, Right>]
public readonly partial struct ExplicitCommand;

[InlineUnion<Recent, Archived, string, int, long, DateTime, Guid, decimal>]
public readonly partial struct MixedHistory;

[ZendiatorModule]
public sealed class CommandRoutes
{
    public static void Configure(ZendiatorConfiguration c) => c.AddHandler<Both>();
}

public sealed class GeneratedUnionTests
{
    [Fact]
    public void Registration_and_attribute_store_changing_cases_without_boxing()
    {
        var services = new ServiceCollection();
        services.AddZendiator<GeneratedUnionTests>(c =>
        {
            c.GenerateRequestUnion("OrderCommand");
            c.RequestUnion<ExplicitCommand>();
            c.AddModule<CommandRoutes>();
        });
        using var provider = services.BuildServiceProvider(true);
        var mediator = provider.GetRequiredService<Generated.GeneratedUnionTests.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<ArgumentException>(() => mediator.Send(default(Generated.GeneratedUnionTests.OrderCommand), token));
        Assert.Throws<ArgumentException>(() => mediator.Send(default(ExplicitCommand), token));
        Generated.GeneratedUnionTests.OrderCommand first = new Left(11);
        Assert.Equal(11, mediator.Send(in first, token));
        ExplicitCommand second = new Right(7);
        Assert.Equal(-7, mediator.Send(in second, token));

        var sum = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++)
        {
            Generated.GeneratedUnionTests.OrderCommand generated = (i & 1) == 0 ? new Left(i) : new Right(i);
            ExplicitCommand declared = (i & 1) == 0 ? new Left(i) : new Right(i);
            sum += mediator.Send(in generated, token) + mediator.Send(in declared, token);
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(-10_000, sum);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void Typed_access_and_the_union_contract_agree_for_empty_value_and_reference_cases()
    {
        MixedHistory empty = default;
        Assert.False(empty.HasValue);
        Assert.Null(empty.Value);
        Assert.False(empty.TryGetValue(out Recent _));
        MixedHistory recent = new Recent(42);
        Assert.True(recent.HasValue);
        Assert.True(recent.TryGetValue(out Recent item));
        Assert.Equal(42, item.Id);
        Assert.Equal(item, ((IUnion)recent).Value);
        Assert.False(recent.TryGetValue(out Archived? other));
        Assert.Null(other);
        var archive = new Archived(21);
        MixedHistory history = archive;
        Assert.True(history.TryGetValue(out Archived? saved));
        Assert.Same(archive, saved);
        Assert.Same(saved, history.Value);
        Assert.False(history.TryGetValue(out Recent _));
        Assert.Throws<ArgumentNullException>(() => new MixedHistory((Archived)null!));
        MixedHistory last = 1.25m;
        Assert.True(last.TryGetValue(out decimal amount));
        Assert.Equal(1.25m, amount);
        Assert.False(last.TryGetValue(out int _));
    }
}
