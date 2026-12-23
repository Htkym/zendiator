namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class PingAllHandlerA : IRequestHandler<PingAll>
{
    public static List<string> Got { get; } = [];
    public ValueTask HandleAsync(PingAll request, CancellationToken cancellationToken)
    {
        Got.Add("a:" + request.Message);
        return default;
    }
}
