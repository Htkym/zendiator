using Microsoft.Extensions.DependencyInjection;
using Zendiator;
using Zendiator.Testing;

var spy = new ZendiatorSpy();
spy.Replace<Tax, int>((tax, token) => new(tax.Value * 2));
var test = ZendiatorTest.Create<PriceHandler>(middlewares: [new Multiply(3)], spy: spy);
var invoice = new Invoice(7);
var price = await test.SendAsync(invoice);
if (price != 42 || spy.Calls is not [Invoice { Value: 7 }, Tax { Value: 7 }])
    throw new InvalidOperationException("Unexpected invoice pipeline.");
var services = new ServiceCollection();
services.AddZendiator<Invoices>(c => c.AddHandler<PriceHandler>());
Console.WriteLine("Invoice 42, one tax replacement");

[ZendiatorComposition(EmitExecutionPlan = true)]
public sealed class Invoices;

public sealed record Tax(int Value) : IRequest<int>;
public sealed record Invoice(int Value) : IRequest<int>;

[Handler]
public sealed class PriceHandler(TestMediator sender) : IRequestHandler<Invoice, int>
{
    public ValueTask<int> HandleAsync(Invoice invoice, CancellationToken token) =>
        sender.SendAsync(new Tax(invoice.Value), token);
}

[Middleware]
public sealed class Multiply(int factor)
{
    public int After(Invoice invoice, int amount) => amount * factor;
}
