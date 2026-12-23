namespace Zendiator.DiConfiguration.Tests;

[Handler]
public sealed class MixedNotificationHandler : INotificationHandler<MixedNoteFirst>, INotificationHandler<MixedNoteSecond>
{
    public int NotificationResult
    {
        get; private set;
    }
    public ValueTask HandleAsync(MixedNoteFirst notification, CancellationToken cancellationToken) => default;
    ValueTask INotificationHandler<MixedNoteSecond>.HandleAsync(MixedNoteSecond notification, CancellationToken cancellationToken)
    {
        NotificationResult = 7;
        return default;
    }
    public ValueTask HandleAsync(MixedNoteSecond notification, CancellationToken cancellationToken)
    {
        NotificationResult = 99;
        return default;
    }
}
