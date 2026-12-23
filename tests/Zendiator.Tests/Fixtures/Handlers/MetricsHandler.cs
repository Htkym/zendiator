using global::Zendiator;

namespace Zendiator.Tests;

[HandlerOrder(Order = -1)]
[Handler]
public sealed class MetricsHandler(AuditLog log) : ISyncNotificationHandler<UserCreated>
{
    public void Handle(in UserCreated notification, CancellationToken cancellationToken)
    {
        log.Events.Add($"metrics:{notification.UserId}");
    }
}
