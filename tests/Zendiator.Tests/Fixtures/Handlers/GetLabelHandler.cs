using global::Zendiator;

namespace Zendiator.Tests;

[Handler]
public sealed class GetLabelHandler : ISyncRequestHandler<GetLabel, string>
{
    public string Handle(GetLabel request, CancellationToken cancellationToken) => $"label-{request.Id}";
}
