namespace Zendiator;

/// <summary>Consumes one item and reports whether the stream may produce another.</summary>
/// <remarks>
/// The stream calls the sink sequentially. Returning false ends consumption normally even
/// if cancellation follows. The caller owns the sink. A struct sink is copied, so store any
/// state the caller needs in a shared object.
/// </remarks>
public interface IStreamSink<in TItem>
{
    /// <summary>Return true to request another item or false to stop and close the source.</summary>
    ValueTask<bool> OnNextAsync(TItem item, CancellationToken cancellationToken);
}
