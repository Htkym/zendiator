using global::Zendiator;

namespace Zendiator.Tests;

[Handler]
public sealed class ProvisionHandler(AuditLog log) : ISyncNotificationHandler<UserCreated>
{
    public void Handle(in UserCreated notification, CancellationToken cancellationToken)
    {
        log.Events.Add($"provision:{notification.UserId}");
    }
}
