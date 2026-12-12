namespace AqlamAcademy.Infrastructure.Persistence.Services;

/// <summary>Chat limits (configuration section "Chat", e.g. Chat__MessagesPerWindow=30).</summary>
public class ChatOptions
{
    public const string SectionName = "Chat";

    /// <summary>A sender may post this many messages inside <see cref="WindowMinutes"/>: stops floods and scripted spam.</summary>
    public int MessagesPerWindow { get; set; } = 20;
    public int WindowMinutes { get; set; } = 5;

    /// <summary>Suggested replies a staff member may ask for per day (each one may cost a call to the AI service).</summary>
    public int SuggestionsPerDay { get; set; } = 50;

    /// <summary>A message still unread after this many minutes is announced by email, once per unread run; 0 turns the email off.</summary>
    public int UnreadEmailAfterMinutes { get; set; } = 15;
}
