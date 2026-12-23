namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class GetByIdHandler<T> : IRequestHandler<GetById<T>, T>
    where T : class
{
    public ValueTask<T> HandleAsync(GetById<T> request, CancellationToken cancellationToken) =>
        new((T)(object)new Item(request.Id));
}
