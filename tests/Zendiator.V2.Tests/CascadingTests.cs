using CsCheck;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;
using Zendiator.PubSub;

namespace Cascading;

[GenerateRequestJsonPolymorphism]
public abstract partial record Outbox;
public sealed record Stored(List<string> Trace) : Outbox;
public sealed record Saved(List<string> Trace) : INotification;
public readonly record struct Changed(int Value);
public sealed record Save(List<string> Trace, bool Suspend, int Fail, bool Notify) : IRequest<Cascaded<int, Stored, Saved>>;
public sealed record Start(int Value) : ISyncRequest<Cascaded<int, Changed, Finish>>;
public sealed record Finish(int Value) : ISyncRequest;

[Handler]
public sealed class SaveHandler<T> : IRequestHandler<Save, Cascaded<int, Stored, Saved>>
{
    public async ValueTask<Cascaded<int, Stored, Saved>> HandleAsync(Save request, CancellationToken cancellationToken)
    {
        if (request.Suspend)
            await Task.Yield();
        request.Trace.Add("handle");
        if (request.Fail == 1)
            throw new FormatException();
        return new(41, new Stored(request.Trace), request.Notify ? new Saved(request.Trace) : null);
    }
}

[Handler]
public sealed class FollowUp<T>(List<int> trace) : ISyncRequestHandler<Start, Cascaded<int, Changed, Finish>>, ISyncRequestHandler<Finish>
{
    public Cascaded<int, Changed, Finish> Handle(Start request, CancellationToken cancellationToken) =>
        new(request.Value, new(request.Value + 1), new Finish(request.Value + 2));

    public void Handle(Finish request, CancellationToken cancellationToken) => trace.Add(request.Value);
}

[Handler]
public sealed class Audit : INotificationHandler<Saved>
{
    public ValueTask HandleAsync(Saved notification, CancellationToken cancellationToken)
    {
        notification.Trace.Add("static");
        return default;
    }
}

public sealed class Sink : IOutboxSink
{
    public async ValueTask EnqueueAsync<TMessage>(TMessage message, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Assert.IsType<Stored>(message).Trace.Add("outbox");
    }
}

public sealed class Transaction : IMiddleware<Save, int>
{
    public async ValueTask<int> InvokeAsync<TNext>(Save request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<Save, int>
    {
        request.Trace.Add("begin");
        if (request.Fail == 3)
            return 42;
        var value = await next.InvokeAsync(request, token);
        if (request.Fail == 2)
            throw new FormatException();
        request.Trace.Add("commit");
        return value + 1;
    }
}

public sealed class CascadingTests
{
    public sealed record Unobserved : INotification;
    public sealed record Create : IRequest<Cascaded<int, Unobserved>>;

    [Handler]
    public sealed class CreateHandler<T> : IRequestHandler<Create, Cascaded<int, Unobserved>>
    {
        public ValueTask<Cascaded<int, Unobserved>> HandleAsync(Create request, CancellationToken token) =>
            new(new Cascaded<int, Unobserved>(42, new()));
    }

    [Fact]
    public async Task An_async_cascade_with_no_static_subscribers_also_accepts_synchronous_publication()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Create>(c =>
        {
            c.AddHandler<CreateHandler<int>>();
            c.UsePubSub();
        });
        await using var provider = services.BuildServiceProvider(true);
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Create.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(42, await mediator.SendAsync(new Create(), token));
        mediator.Publish(new Unobserved(), token);
    }

    [Fact]
    public async Task The_outbox_precedes_commit_and_only_committed_events_reach_both_sets_of_subscribers()
    {
        var services = new ServiceCollection();
        services.AddScoped<IOutboxSink, Sink>();
        services.AddZendiator<CascadingTests>(c =>
        {
            c.AddHandler<SaveHandler<int>>();
            c.AddHandler<Audit>();
            c.UseMiddleware<Transaction>();
            c.UsePubSub();
        });
        await using var provider = services.BuildServiceProvider(true);
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var mediator = sp.GetRequiredService<Generated.CascadingTests.IZendiator>();
        using var subscription = sp.GetRequiredService<ISubscriber<Saved>>().Subscribe(n => n.Trace.Add("dynamic"));
        await Gen.Select(Gen.Bool, Gen.Int[0, 3], Gen.Bool)
            .SampleAsync(async (suspend, failure, notify) =>
            {
                var save = new Save([], suspend, failure, notify);
                var error = await Record.ExceptionAsync(async () =>
                    Assert.Equal(42, await mediator.SendAsync(save, TestContext.Current.CancellationToken)));
                if (failure is 1 or 2)
                    Assert.IsType<FormatException>(error);
                else
                    Assert.Null(error);
                string[] expected = failure switch
                {
                    1 => ["begin", "handle"],
                    2 => ["begin", "handle", "outbox"],
                    3 => ["begin"],
                    _ when notify => ["begin", "handle", "outbox", "commit", "static", "dynamic"],
                    _ => ["begin", "handle", "outbox", "commit"]
                };
                Assert.Equal(expected, save.Trace);
            }, iter: 1_000);
    }

    [Fact]
    public void Synchronous_follow_ups_publish_plain_values_and_send_requests_in_order()
    {
        var trace = new List<int>();
        var services = new ServiceCollection().AddSingleton(trace);
        services.AddZendiator<Start>(c =>
        {
            c.AddHandler<FollowUp<int>>();
            c.UsePubSub();
        });
        using var provider = services.BuildServiceProvider(true);
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        using var subscription = sp.GetRequiredService<ISyncSubscriber<Changed>>().Subscribe((Changed n) => trace.Add(n.Value));
        var mediator = sp.GetRequiredService<Generated.Start.IZendiator>();
        Assert.Equal(40, mediator.Send(new Start(40), TestContext.Current.CancellationToken));
        Assert.Equal([41, 42], trace);
    }
}
