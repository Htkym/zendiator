using global::Zendiator;

namespace Zendiator.Tests;

[HandlerOrder(Order = 0)]
[Handler]
public sealed class AlphaHandler(AuditLog log) : ISyncNotificationHandler<UserCreated>
{
    public void Handle(in UserCreated notification, CancellationToken cancellationToken)
    {
        log.Events.Add("alpha");
    }
}
