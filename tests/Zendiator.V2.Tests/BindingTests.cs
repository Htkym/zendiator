using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator;

namespace Binding;

public sealed class Billing;
public abstract record Invoice(List<string> Trace) : INotification;
public sealed record Paid(List<string> Trace) : Invoice(Trace);

[Handler]
[UseMiddleware<SubscriberAudit>]
public sealed class Journal : INotificationHandler<Invoice>, INotificationHandler<Paid>
{
    public ValueTask HandleAsync(Invoice notification, CancellationToken token)
    {
        notification.Trace.Add("invoice");
        return default;
    }

    public ValueTask HandleAsync(Paid notification, CancellationToken token)
    {
        notification.Trace.Add("paid");
        return default;
    }
}

[Middleware]
public sealed class SubscriberAudit
{
    public void Before(Invoice notification) => notification.Trace.Add("before");
    public void After(Invoice notification) => notification.Trace.Add("after");
}

[Handler]
[HandlerOrder(2)]
public sealed class Ledger : INotificationHandler<Paid>
{
    public ValueTask HandleAsync(Paid notification, CancellationToken token)
    {
        notification.Trace.Add("ledger");
        return default;
    }
}

public sealed record Price(int Value) : IMultiRequest<int>;

[Middleware]
public sealed class Adjust
{
    public Price Before(Price request) => request with { Value = request.Value + 1 };
}

[Handler]
[UseMiddleware<Adjust>]
public sealed class Adjusted : IRequestHandler<Price, int>
{
    public ValueTask<int> HandleAsync(Price request, CancellationToken token) => new(request.Value);
}

[Handler]
public sealed class Original : IRequestHandler<Price, int>
{
    public ValueTask<int> HandleAsync(Price request, CancellationToken token) => new(request.Value);
}

public interface ISecured
{
    List<string> Trace
    {
        get;
    }
    Exception? Denied
    {
        get;
    }
}

public sealed record Charge(List<string> Trace, Exception? Denied = null) : IRequest<int>, ISecured
{
    [Handler]
    public static Task<int> HandleAsync(Charge request, CancellationToken token)
    {
        request.Trace.Add("charge");
        return Task.FromResult(42);
    }
}

[Middleware]
public sealed class Authorization
{
    public readonly struct Permission(List<string> trace) : IDisposable
    {
        void IDisposable.Dispose() => trace.Add("released");
    }

    public Permission Before(in ISecured request)
    {
        if (request.Denied != null)
            throw request.Denied;
        request.Trace.Add("authorized");
        return new(request.Trace);
    }
}

public sealed class BindingTests
{
    private static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddZendiator<Billing>(c =>
        {
            c.ScanHandlers<Billing>();
            c.UseMiddleware<Authorization>(when: static r => r.IsAssignableTo<ISecured>());
        });
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public async Task Each_subscription_calls_its_declared_overload_inside_its_own_middleware()
    {
        await using var provider = Build();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Billing.IZendiator>();
        var paid = new Paid([]);
        await mediator.PublishAsync(paid, TestContext.Current.CancellationToken);
        Assert.Equal(["before", "invoice", "after", "before", "paid", "after", "ledger"], paid.Trace);
    }

    [Fact]
    public async Task Handler_attributes_only_transform_their_branch()
    {
        await using var provider = Build();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Billing.IZendiator>();
        var results = await mediator.SendAllAsync(new Price(1), TestContext.Current.CancellationToken);
        Assert.Equal([2, 1], results);
    }

    [Fact]
    public async Task Interface_gate_only_releases_acquired_state_and_preserves_the_denial()
    {
        await using var provider = Build();
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<Generated.Billing.IZendiator>();
        var token = TestContext.Current.CancellationToken;
        var denied = new Charge([], new UnauthorizedAccessException());
        var error = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await mediator.SendAsync(denied, token));
        Assert.Same(denied.Denied, error);
        Assert.Empty(denied.Trace);
        var valid = new Charge([]);
        Assert.Equal(42, await mediator.SendAsync(valid, token));
        Assert.Equal(["authorized", "charge", "released"], valid.Trace);
    }
}
