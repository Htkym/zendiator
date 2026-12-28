namespace Zendiator;

public interface IOutboxSink
{
    ValueTask EnqueueAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default);
}

public readonly record struct Cascaded<TResponse, TMessage>(TResponse Response, TMessage? Message);

public readonly record struct Cascaded<TResponse, TFirst, TSecond>(TResponse Response, TFirst? First, TSecond? Second);
