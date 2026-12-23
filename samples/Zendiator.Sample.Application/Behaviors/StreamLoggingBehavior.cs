using Microsoft.Extensions.Logging;

namespace Zendiator.Sample.Application;

[Middleware]
public sealed class StreamLoggingBehavior<TRequest, TItem>(ILogger<StreamLoggingBehavior<TRequest, TItem>> logger)
    where TRequest : IStreamRequest<TItem>
{
    public void Before(TRequest request) => logger.LogInformation("Streaming {Request}", typeof(TRequest).Name);

    public void Finally(TRequest request) => logger.LogInformation("Streamed {Request}", typeof(TRequest).Name);
}
