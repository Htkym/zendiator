using global::Zendiator;

namespace Zendiator.Tests;

[Middleware]
public sealed class QuoteTaxBehavior : IMiddleware<GetQuotes, Quote>
{
    public async ValueTask<Quote> InvokeAsync<TNext>(GetQuotes request, TNext next, CancellationToken cancellationToken)
        where TNext : struct, IContinuation<GetQuotes, Quote>
    {
        var quote = await next.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
        return quote with
        {
            Price = quote.Price * 1.1m
        };
    }
}
