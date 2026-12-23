namespace Zendiator.DiConfiguration.Tests;

[HandlerOrder(Order = 0)]
[Handler]
public sealed class ChangedSecond : INotificationHandler<Changed>
{
    public static List<int> Seen { get; } = [];
    public ValueTask HandleAsync(Changed notification, CancellationToken cancellationToken)
    {
        Seen.Add(notification.Id * 10);
        ChangedOrder.Events.Add("second:" + notification.Id);
        return default;
    }
}
