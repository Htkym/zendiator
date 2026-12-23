using Microsoft.Extensions.Logging;

namespace Zendiator.Sample.Application;

[Middleware]
public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    where TRequest : IRequest<TResponse>
{
    public void Before(TRequest request) => logger.LogInformation("Handling {Request}", typeof(TRequest).Name);

    public void Finally(TRequest request) => logger.LogInformation("Handled {Request}", typeof(TRequest).Name);
}
