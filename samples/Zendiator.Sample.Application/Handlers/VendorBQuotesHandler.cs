using Zendiator.Sample.Contracts;

namespace Zendiator.Sample.Application;

[HandlerOrder(Order = 1)]
[Handler]
public sealed class VendorBQuotesHandler : IRequestHandler<GetHouseholdQuotes, HouseholdQuote>
{
    public ValueTask<HouseholdQuote> HandleAsync(GetHouseholdQuotes request, CancellationToken cancellationToken) =>
        new(new HouseholdQuote("B", 200m));
}
