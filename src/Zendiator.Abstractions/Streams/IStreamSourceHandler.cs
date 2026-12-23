namespace Zendiator;

/// <summary>Opens one typed, asynchronous cursor for a streaming request.</summary>
/// <remarks>
/// Each enumeration opens an independent cursor on the first move. Use a class or struct
/// accessible to the generated route. The pipeline disposes the cursor before unwinding
/// middleware. DI retains ownership of the services it creates.
/// </remarks>
public interface IStreamSourceHandler<TRequest, TItem, TCursor>
    where TRequest : IStreamRequest<TItem>
    where TCursor : IAsyncEnumerator<TItem>
{
    /// <summary>Returns one cursor operation consumed once by the generated route.</summary>
    ValueTask<TCursor> OpenAsync(TRequest request, CancellationToken cancellationToken);
}
