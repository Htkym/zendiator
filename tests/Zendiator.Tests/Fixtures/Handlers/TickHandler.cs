using global::Zendiator;

namespace Zendiator.Tests;

[Handler]
public sealed class TickHandler : ISyncNotificationHandler<Tick>
{
    public static int Sum;
    public void Handle(in Tick notification, CancellationToken cancellationToken)
    {
        Interlocked.Add(ref Sum, notification.N);
    }
}
