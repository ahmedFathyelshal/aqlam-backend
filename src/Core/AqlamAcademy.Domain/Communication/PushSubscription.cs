namespace AqlamAcademy.Domain.Communication;

/// <summary>
/// A browser that agreed to receive push notifications for one user. The endpoint is the browser vendor's address
/// for that browser; it is unique, so signing in as someone else on the same browser moves the subscription.
/// </summary>
public class PushSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Which kinds of notification a person does not want pushed to their browsers (they still appear in the bell).
/// One bit per <see cref="NotificationType"/> value; no row means everything is pushed.
/// </summary>
public class PushPreference
{
    public Guid UserId { get; set; }
    public int MutedTypes { get; set; }

    public static int Bit(NotificationType type) => 1 << (int)type;
}
