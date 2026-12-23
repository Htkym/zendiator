using global::Zendiator;

namespace Zendiator.Tests;

[Handler]
public sealed class ChangedHandler<T> : ISyncNotificationHandler<Changed<T>>
{
    public static List<string?> Seen { get; } = [];
    public void Handle(in Changed<T> notification, CancellationToken cancellationToken)
    {
        Seen.Add(notification.Value?.ToString());
    }
}
