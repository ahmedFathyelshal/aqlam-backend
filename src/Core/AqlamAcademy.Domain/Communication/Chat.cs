namespace AqlamAcademy.Domain.Communication;

/// <summary>
/// A one-to-one conversation between two people of the same organization, where at least one is staff.
/// Platform store, so a parent with children in two schools sees one inbox. The pair is stored in a fixed order
/// (lower id first) so there is exactly one conversation per pair and organization.
/// </summary>
public class ChatConversation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid UserLowId { get; set; }
    public Guid UserHighId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastMessageAtUtc { get; set; }
    public Guid? LastSenderUserId { get; set; }
    public string? LastMessagePreview { get; set; }

    /// <summary>When each side last opened the conversation; messages from the other side after this are unread.</summary>
    public DateTime? LowReadAtUtc { get; set; }
    public DateTime? HighReadAtUtc { get; set; }

    /// <summary>When each side was last emailed about unread messages; no second email until they have read again.</summary>
    public DateTime? LowEmailedAtUtc { get; set; }
    public DateTime? HighEmailedAtUtc { get; set; }

    public static (Guid Low, Guid High) Order(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);
    public bool Includes(Guid userId) => userId == UserLowId || userId == UserHighId;
    public Guid Other(Guid userId) => userId == UserLowId ? UserHighId : UserLowId;
}

/// <summary>A chat message. Never edited or deleted; a moderator can hide it, and the text stays for the record.</summary>
public class ChatMessage
{
    public const int MaxLength = 2000;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public Guid SenderUserId { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? HiddenAtUtc { get; set; }
    public Guid? HiddenByUserId { get; set; }
}

/// <summary>A participant's report of a message to the platform's moderators.</summary>
public class ChatReport
{
    public const int MaxReasonLength = 500;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid ReporterUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? ResolvedAtUtc { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public bool MessageHidden { get; set; }
}
