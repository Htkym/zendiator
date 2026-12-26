using Xunit;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Fact]
    public void Sse_and_get_cannot_share_the_same_http_method_and_pattern()
    {
        var source = SyncCompilation(Imports + """
            [MapGet("/orders")]
            public sealed record Find : IRequest<int>
            {
                [Handler] public static ValueTask<int> HandleAsync(Find request) => new(1);
            }
            [MapSse("/ORDERS")]
            public sealed record Events : IStreamRequest<int>
            {
                [Handler] public static System.Collections.Generic.IAsyncEnumerable<int> Handle(Events request) => throw new NotImplementedException();
            }
            """ + Configure(), "Duplicate");
        var driver = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken);
        Assert.Contains(driver.GetRunResult().Diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains("Duplicate HTTP GET", StringComparison.Ordinal));
    }
}
