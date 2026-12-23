namespace Zendiator.DiConfiguration.Tests;

[Handler(Lifetime = Microsoft.Extensions.DependencyInjection.ServiceLifetime.Transient)]
public sealed class AddHandler : IRequestHandler<Add, int>
{
    public ValueTask<int> HandleAsync(Add request, CancellationToken cancellationToken) =>
        new(request.Left + request.Right);
}
