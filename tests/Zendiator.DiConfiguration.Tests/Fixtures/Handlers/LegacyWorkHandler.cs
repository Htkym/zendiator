namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class LegacyWorkHandler : ICommandHandler<LegacyWork>
{
    public ValueTask<Unit> HandleAsync(LegacyWork request, CancellationToken cancellationToken) => new(Unit.Value);
}
