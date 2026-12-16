using AqlamAcademy.Application.Common.Models;

namespace AqlamAcademy.Application.Features.Communication;

public record ChatConversationDto(
    Guid Id,
    Guid OrganizationId,
    string OrganizationName,
    string OrganizationSlug,
    Guid OtherUserId,
    string OtherName,
    string OtherRole,
    string? LastMessagePreview,
    DateTime? LastMessageAtUtc,
    bool LastMessageMine,
    int UnreadCount,
    bool ChatOpen = true);

public record ChatInboxDto(int UnreadTotal, IReadOnlyList<ChatConversationDto> Items);

public record ChatMessageDto(Guid Id, Guid SenderUserId, bool Mine, string? Body, bool IsHidden, DateTime CreatedAtUtc);

public record ChatThreadDto(ChatConversationDto Conversation, IReadOnlyList<ChatMessageDto> Messages);

public record ChatOrganizationDto(Guid Id, string Name, string Slug);

/// <summary>Status: Ready (Text is a draft), NoQuestion, NoCourses (no enrolled course has the helper on), NotCovered.</summary>
public record ChatSuggestionDto(string Status, string? Text, IReadOnlyList<string> Sources, string Provider);

/// <summary>A draft reply for staff, worded only from the teacher's own lessons. It is never sent by itself.</summary>
public interface IChatSuggestionService
{
    Task<Result<ChatSuggestionDto>> SuggestAsync(Guid conversationId, CancellationToken cancellationToken);
}

public record ChatContactDto(Guid UserId, string Name, string Role);

public record StartChatRequest(Guid OrganizationId, Guid UserId);
public record SendChatMessageRequest(string Body);
public record ReportChatMessageRequest(string Reason);

public record ChatReportDto(
    Guid Id,
    Guid MessageId,
    Guid ConversationId,
    string OrganizationName,
    string ReporterName,
    string Reason,
    DateTime CreatedAtUtc,
    bool Resolved,
    bool MessageHidden,
    IReadOnlyList<ChatReportLineDto> Context);

public record ChatReportLineDto(Guid MessageId, string SenderName, string Body, DateTime CreatedAtUtc, bool IsReported, bool IsHidden);

public record ResolveChatReportRequest(bool HideMessage);

/// <summary>Who may write to whom, and the conversations themselves (stories of Epic 12).</summary>
public interface IChatService
{
    Task<ChatInboxDto> InboxAsync(CancellationToken cancellationToken);
    Task<int> UnreadTotalAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ChatOrganizationDto>> OrganizationsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ChatContactDto>> ContactsAsync(Guid organizationId, string? search, CancellationToken cancellationToken);
    Task<Result<ChatConversationDto>> StartAsync(StartChatRequest request, CancellationToken cancellationToken);
    Task<Result<ChatThreadDto>> OpenAsync(Guid conversationId, DateTime? after, CancellationToken cancellationToken);
    Task<Result<ChatMessageDto>> SendAsync(Guid conversationId, string body, CancellationToken cancellationToken);
    Task<Result> ReportAsync(Guid messageId, string reason, CancellationToken cancellationToken);
}

public interface IChatModerationService
{
    Task<IReadOnlyList<ChatReportDto>> ListReportsAsync(bool openOnly, CancellationToken cancellationToken);
    Task<Result> ResolveAsync(Guid reportId, bool hideMessage, CancellationToken cancellationToken);
}
