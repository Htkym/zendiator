namespace Zendiator;

/// <summary>Produces an asynchronous enumerable for a streaming request.</summary>
/// <remarks>
/// The generated stream rents a cursor per enumeration and opens the producer on the first move.
/// The generator can run a supported iterator body directly in the cursor. Otherwise it enumerates
/// the returned sequence. Keep the DI scope alive until the enumerator finishes disposal.
/// </remarks>
public interface IStreamHandler<TRequest, TItem>
    where TRequest : IStreamRequest<TItem>
{
    /// <summary>Returns an enumerable whose cursor is acquired once for this enumeration.</summary>
    IAsyncEnumerable<TItem> Handle(TRequest request, CancellationToken cancellationToken);
}
