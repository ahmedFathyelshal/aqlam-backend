using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Communication;
using AqlamAcademy.Domain.Learning;
using AqlamAcademy.Domain.Organizations;
using AqlamAcademy.Infrastructure.Persistence.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Services;

/// <summary>
/// Drafts a reply for a teacher to a student's (or parent's) last message. Rules: staff of the school only; it reads
/// only the lessons of courses the person is enrolled in AND whose teacher switched the AI helper on; if the lessons do
/// not cover the question it says so and writes nothing; the draft is returned to the teacher, who edits and sends it
/// (nothing is ever sent by the AI). Only the question text leaves the platform, never names or ids.
/// </summary>
public class ChatSuggestionService(
    ApplicationDbContext platform,
    TenantDbContext tenant,
    ICurrentUserService currentUser,
    ICurrentOrganization currentOrganization,
    IAuditLog audit,
    IOptions<AiOptions> ai,
    IOptions<ChatOptions> chatOptions,
    LocalTutorModel local,
    AnthropicTutorModel anthropic) : IChatSuggestionService
{
    private const string Guidance =
        "This is a draft reply written by the teacher to the student, who will review it before sending. Write it in the teacher's voice, directly to the student, without mentioning an AI or these passages.";

    private const string Action = "chat.suggest";

    public async Task<Result<ChatSuggestionDto>> SuggestAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var me = currentUser.UserId;
        if (currentOrganization.OrganizationId is not { } orgId)
            return Result<ChatSuggestionDto>.NotFound("Organization not found.");

        var conversation = await platform.ChatConversations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);
        if (conversation is null || !conversation.Includes(me) || conversation.OrganizationId != orgId)
            return Result<ChatSuggestionDto>.NotFound("Conversation not found.");
        var roles = await platform.Memberships.AsNoTracking()
            .Where(m => m.OrganizationId == orgId && m.UserId == me && m.Status == MembershipStatus.Active).Select(m => m.Roles).FirstOrDefaultAsync(cancellationToken);
        if ((roles & ChatService.StaffRoles) == 0)
            return Result<ChatSuggestionDto>.Failure(ResultErrorType.Forbidden, "Only staff can ask for a suggested reply.");
        if (!await platform.Organizations.AnyAsync(o => o.Id == orgId && o.ChatEnabled, cancellationToken))
            return Result<ChatSuggestionDto>.Failure(ResultErrorType.Forbidden, "Chat is switched off here.");

        var today = DateTime.UtcNow.Date;
        var used = await platform.AuditEntries.CountAsync(a => a.Action == Action && a.ActorUserId == me && a.AtUtc >= today, cancellationToken);
        if (used >= Math.Max(0, chatOptions.Value.SuggestionsPerDay))
            return Result<ChatSuggestionDto>.Failure(ResultErrorType.TooManyRequests, "You have used today's suggested replies.");

        var otherId = conversation.Other(me);
        var question = await platform.ChatMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.SenderUserId == otherId && m.HiddenAtUtc == null)
            .OrderByDescending(m => m.CreatedAtUtc).Select(m => m.Body).FirstOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(question))
            return Result<ChatSuggestionDto>.Success(new ChatSuggestionDto("NoQuestion", null, [], string.Empty));
        question = question.Trim();
        if (question.Length > 500)
            question = question[..500];

        // The person asking, or for a parent their children, and the courses they study with the helper switched on.
        var learners = await platform.ParentLinks.AsNoTracking().Where(l => l.ParentUserId == otherId).Select(l => l.ChildUserId).ToListAsync(cancellationToken);
        learners.Add(otherId);
        var enrolled = await platform.Enrollments.AsNoTracking()
            .Where(e => learners.Contains(e.UserId) && e.OrganizationId == orgId && e.Status == EnrollmentStatus.Active)
            .Select(e => e.CourseId).Distinct().ToListAsync(cancellationToken);
        var enabled = await tenant.CourseAiSettings.AsNoTracking().Where(s => enrolled.Contains(s.CourseId) && s.IsEnabled).Select(s => s.CourseId).ToListAsync(cancellationToken);
        if (enabled.Count == 0)
            return Result<ChatSuggestionDto>.Success(new ChatSuggestionDto("NoCourses", null, [], string.Empty));

        var courses = await tenant.Courses.AsNoTracking().Include(c => c.Chapters).ThenInclude(ch => ch.Lessons).ThenInclude(l => l.Resources)
            .AsSplitQuery().Where(c => enabled.Contains(c.Id)).ToListAsync(cancellationToken);
        var passages = courses.SelectMany(c => KnowledgeBase.Build(c, _ => true)).ToList();
        var found = KnowledgeBase.Retrieve(passages, question, null, Math.Max(1, ai.Value.PassagesPerQuestion));
        var options = ai.Value;
        if (found.Passages.Count == 0 || found.Coverage < options.MinCoverage)
            return await DoneAsync(conversationId, "NotCovered", null, [], string.Empty, cancellationToken);

        var reply = options.UsesAnthropic ? await anthropic.AnswerAsync(question, found, Guidance, Language(question), cancellationToken) : null;
        if (reply is not null && reply.Answer.Trim() == AnthropicTutorModel.NotCovered)
            return await DoneAsync(conversationId, "NotCovered", null, [], reply.Provider, cancellationToken);
        reply ??= local.Answer(found, options.MaxAnswerChars);

        var sources = found.Passages.Select(p => p.LessonTitle).Distinct().Take(3).ToList();
        return await DoneAsync(conversationId, "Ready", reply.Answer, sources, reply.Provider, cancellationToken);
    }

    private async Task<Result<ChatSuggestionDto>> DoneAsync(Guid conversationId, string status, string? text, IReadOnlyList<string> sources, string provider, CancellationToken cancellationToken)
    {
        // The audit line holds no message text: only that, when and with what outcome.
        await audit.WriteAsync(Action, currentUser.UserId, null, currentOrganization.OrganizationId, $"conversation={conversationId} status={status} provider={provider}", cancellationToken);
        return Result<ChatSuggestionDto>.Success(new ChatSuggestionDto(status, text, sources, provider));
    }

    private static string Language(string text) => text.Any(c => c is >= '\u0600' and <= '\u06FF') ? "ar" : "en";
}
