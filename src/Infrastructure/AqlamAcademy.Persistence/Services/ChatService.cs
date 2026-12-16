using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Communication;
using AqlamAcademy.Domain.Communication;
using AqlamAcademy.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace AqlamAcademy.Infrastructure.Persistence.Services;

/// <summary>
/// One-to-one chat inside an organization. Rules: both people are active members; at least one is staff (so
/// students never write to students, parents never to parents or students); a student may always write to staff, a
/// parent only while linked to a child of the organization; the organization can switch chat off; at most <see cref="ChatOptions.MessagesPerWindow"/> messages in
/// <see cref="ChatOptions.WindowMinutes"/> minutes. Messages are never edited or deleted; participants can report, moderators can hide.
/// </summary>
public class ChatService(
    ApplicationDbContext platform,
    ICurrentUserService currentUser,
    IAuditLog audit,
    INotifier notifier,
    Microsoft.Extensions.Options.IOptions<ChatOptions> options) : IChatService, IChatModerationService
{
    public const OrganizationRole StaffRoles = OrganizationRole.Owner | OrganizationRole.Admin | OrganizationRole.AcademicCoordinator
                                               | OrganizationRole.Teacher | OrganizationRole.Assistant;

    private const int ThreadPageSize = 100;
    private const int InboxSize = 100;
    private const int ContactsPageSize = 30;

    private Guid Me => currentUser.UserId;

    // ---------- Inbox ----------

    public async Task<ChatInboxDto> InboxAsync(CancellationToken cancellationToken)
    {
        var me = Me;
        var conversations = await platform.ChatConversations.AsNoTracking()
            .Where(c => c.UserLowId == me || c.UserHighId == me)
            .OrderByDescending(c => c.LastMessageAtUtc ?? c.CreatedAtUtc)
            .Take(InboxSize)
            .ToListAsync(cancellationToken);
        var unread = await UnreadByConversationAsync(cancellationToken);
        var items = await ToDtosAsync(conversations, unread, cancellationToken);
        return new ChatInboxDto(unread.Values.Sum(), items);
    }

    public async Task<int> UnreadTotalAsync(CancellationToken cancellationToken) =>
        (await UnreadByConversationAsync(cancellationToken)).Values.Sum();

    private async Task<Dictionary<Guid, int>> UnreadByConversationAsync(CancellationToken cancellationToken)
    {
        var me = Me;
        var rows = await (
                from m in platform.ChatMessages.AsNoTracking()
                join c in platform.ChatConversations.AsNoTracking() on m.ConversationId equals c.Id
                where (c.UserLowId == me || c.UserHighId == me)
                      && m.SenderUserId != me
                      && m.HiddenAtUtc == null
                      && (c.UserLowId == me
                          ? (c.LowReadAtUtc == null || m.CreatedAtUtc > c.LowReadAtUtc)
                          : (c.HighReadAtUtc == null || m.CreatedAtUtc > c.HighReadAtUtc))
                group m by c.Id into g
                select new { Id = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => r.Count);
    }

    private async Task<List<ChatConversationDto>> ToDtosAsync(List<ChatConversation> conversations, IReadOnlyDictionary<Guid, int> unread, CancellationToken cancellationToken)
    {
        if (conversations.Count == 0)
            return [];
        var me = Me;
        var otherIds = conversations.Select(c => c.Other(me)).Distinct().ToList();
        var orgIds = conversations.Select(c => c.OrganizationId).Distinct().ToList();

        var users = await platform.Users.AsNoTracking().Where(u => otherIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName }).ToDictionaryAsync(u => u.Id, cancellationToken);
        var orgs = await platform.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id))
            .Select(o => new { o.Id, o.Name, o.Slug, Open = o.ChatEnabled && o.Status == OrganizationStatus.Active }).ToDictionaryAsync(o => o.Id, cancellationToken);
        var roles = await platform.Memberships.AsNoTracking()
            .Where(m => orgIds.Contains(m.OrganizationId) && otherIds.Contains(m.UserId))
            .Select(m => new { m.OrganizationId, m.UserId, m.Roles }).ToListAsync(cancellationToken);

        return conversations.Select(c =>
        {
            var other = c.Other(me);
            var name = users.TryGetValue(other, out var u) ? (string.IsNullOrWhiteSpace(u.FullName) ? u.UserName ?? string.Empty : u.FullName) : string.Empty;
            var role = roles.FirstOrDefault(r => r.OrganizationId == c.OrganizationId && r.UserId == other)?.Roles ?? OrganizationRole.None;
            return new ChatConversationDto(c.Id, c.OrganizationId, orgs.TryGetValue(c.OrganizationId, out var org) ? org.Name : string.Empty, org?.Slug ?? string.Empty, other, name, RoleLabel(role),
                c.LastMessagePreview, c.LastMessageAtUtc, c.LastSenderUserId == me, unread.GetValueOrDefault(c.Id), org?.Open ?? false);
        }).ToList();
    }

    public static string RoleLabel(OrganizationRole roles) =>
        roles.HasFlag(OrganizationRole.Teacher) ? "Teacher"
        : roles.HasFlag(OrganizationRole.Assistant) ? "Assistant"
        : roles.HasFlag(OrganizationRole.AcademicCoordinator) ? "Coordinator"
        : roles.HasFlag(OrganizationRole.Owner) ? "Owner"
        : roles.HasFlag(OrganizationRole.Admin) ? "Admin"
        : roles.HasFlag(OrganizationRole.Student) ? "Student"
        : roles.HasFlag(OrganizationRole.Parent) ? "Parent"
        : "Member";

    // ---------- Who can I write to ----------

    public async Task<IReadOnlyList<ChatContactDto>> ContactsAsync(Guid organizationId, string? search, CancellationToken cancellationToken)
    {
        var me = Me;
        if (!await ChatOpenAsync(organizationId, cancellationToken))
            return [];
        var mine = await ActiveMembershipAsync(organizationId, me, cancellationToken);
        if (mine is null && !await ParentOfMemberAsync(organizationId, me, cancellationToken))
            return [];

        var iAmStaff = mine is not null && (mine.Roles & StaffRoles) != 0;
        var members = platform.Memberships.AsNoTracking()
            .Where(m => m.OrganizationId == organizationId && m.Status == MembershipStatus.Active && m.UserId != me);
        // Staff reach staff, students and linked parents; everyone else reaches staff only.
        members = iAmStaff
            ? members.Where(m => (m.Roles & (StaffRoles | OrganizationRole.Student)) != 0
                                 || ((m.Roles & OrganizationRole.Parent) != 0 && platform.ParentLinks.Any(l => l.ParentUserId == m.UserId)))
            : members.Where(m => (m.Roles & StaffRoles) != 0);

        var query = from m in members
                    join u in platform.Users.AsNoTracking() on m.UserId equals u.Id
                    select new { m.UserId, u.FullName, u.UserName, m.Roles };
        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
            query = query.Where(x => EF.Functions.ILike(x.FullName, $"%{term}%") || (x.UserName != null && EF.Functions.ILike(x.UserName, $"%{term}%")));

        var rows = await query.OrderBy(x => x.FullName).ThenBy(x => x.UserName).Take(ContactsPageSize).ToListAsync(cancellationToken);
        return rows.Select(x => new ChatContactDto(x.UserId, string.IsNullOrWhiteSpace(x.FullName) ? x.UserName ?? string.Empty : x.FullName, RoleLabel(x.Roles))).ToList();
    }

    public async Task<IReadOnlyList<ChatOrganizationDto>> OrganizationsAsync(CancellationToken cancellationToken)
    {
        var me = Me;
        var own = platform.Memberships.AsNoTracking().Where(m => m.UserId == me && m.Status == MembershipStatus.Active).Select(m => m.OrganizationId);
        var viaChildren = from l in platform.ParentLinks.AsNoTracking()
                          join m in platform.Memberships.AsNoTracking() on l.ChildUserId equals m.UserId
                          where l.ParentUserId == me && m.Status == MembershipStatus.Active
                          select m.OrganizationId;
        var ids = await own.Union(viaChildren).ToListAsync(cancellationToken);
        return await platform.Organizations.AsNoTracking().Where(o => ids.Contains(o.Id) && o.Status == OrganizationStatus.Active && o.ChatEnabled)
            .OrderBy(o => o.Name).Select(o => new ChatOrganizationDto(o.Id, o.Name, o.Slug)).ToListAsync(cancellationToken);
    }

    private Task<Membership?> ActiveMembershipAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) =>
        platform.Memberships.AsNoTracking().FirstOrDefaultAsync(m => m.OrganizationId == organizationId && m.UserId == userId && m.Status == MembershipStatus.Active, cancellationToken);

    private Task<bool> ChatOpenAsync(Guid organizationId, CancellationToken cancellationToken) =>
        platform.Organizations.AsNoTracking().AnyAsync(o => o.Id == organizationId && o.Status == OrganizationStatus.Active && o.ChatEnabled, cancellationToken);

    /// <summary>The single place that decides whether two people may chat.</summary>
    private async Task<bool> MayMessageAsync(Guid organizationId, Guid a, Guid b, CancellationToken cancellationToken)
    {
        if (a == b || !await ChatOpenAsync(organizationId, cancellationToken))
            return false;
        var members = await platform.Memberships.AsNoTracking()
            .Where(m => m.OrganizationId == organizationId && m.Status == MembershipStatus.Active && (m.UserId == a || m.UserId == b))
            .Select(m => new { m.UserId, m.Roles }).ToListAsync(cancellationToken);
        var rolesOf = (Guid id) => members.FirstOrDefault(m => m.UserId == id)?.Roles ?? OrganizationRole.None;

        if (((rolesOf(a) | rolesOf(b)) & StaffRoles) == 0)
            return false;
        foreach (var id in new[] { a, b })
        {
            var roles = rolesOf(id);
            if ((roles & StaffRoles) != 0 || roles.HasFlag(OrganizationRole.Student))
                continue;
            // A parent writes to the school while linked to a child who studies there, even without a membership of their own.
            if (await ParentOfMemberAsync(organizationId, id, cancellationToken))
                continue;
            return false;
        }
        return true;
    }

    /// <summary>A parent may write to the organization only while linked to a child who is an active member of it.</summary>
    private Task<bool> ParentOfMemberAsync(Guid organizationId, Guid parentUserId, CancellationToken cancellationToken) =>
        (from l in platform.ParentLinks.AsNoTracking()
         join m in platform.Memberships.AsNoTracking() on l.ChildUserId equals m.UserId
         where l.ParentUserId == parentUserId && m.OrganizationId == organizationId && m.Status == MembershipStatus.Active
         select l.Id).AnyAsync(cancellationToken);

    // ---------- Conversations ----------

    public async Task<Result<ChatConversationDto>> StartAsync(StartChatRequest request, CancellationToken cancellationToken)
    {
        var me = Me;
        if (!await MayMessageAsync(request.OrganizationId, me, request.UserId, cancellationToken))
            return Result<ChatConversationDto>.Failure(ResultErrorType.Forbidden, "You can't message this person.");

        var (low, high) = ChatConversation.Order(me, request.UserId);
        var conversation = await platform.ChatConversations.FirstOrDefaultAsync(c => c.OrganizationId == request.OrganizationId && c.UserLowId == low && c.UserHighId == high, cancellationToken);
        if (conversation is null)
        {
            conversation = new ChatConversation { OrganizationId = request.OrganizationId, UserLowId = low, UserHighId = high };
            platform.ChatConversations.Add(conversation);
            try
            {
                await platform.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Both people opened it at the same moment: use the one that won.
                platform.Entry(conversation).State = EntityState.Detached;
                conversation = await platform.ChatConversations.FirstAsync(c => c.OrganizationId == request.OrganizationId && c.UserLowId == low && c.UserHighId == high, cancellationToken);
            }
        }
        var dto = (await ToDtosAsync([conversation], new Dictionary<Guid, int>(), cancellationToken))[0];
        return Result<ChatConversationDto>.Success(dto);
    }

    public async Task<Result<ChatThreadDto>> OpenAsync(Guid conversationId, DateTime? after, CancellationToken cancellationToken)
    {
        var me = Me;
        var conversation = await platform.ChatConversations.FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);
        if (conversation is null || !conversation.Includes(me))
            return Result<ChatThreadDto>.NotFound("Conversation not found.");

        var query = platform.ChatMessages.AsNoTracking().Where(m => m.ConversationId == conversationId);
        if (after is { } since)
            query = query.Where(m => m.CreatedAtUtc > since.ToUniversalTime());
        var rows = await query.OrderByDescending(m => m.CreatedAtUtc).Take(ThreadPageSize).ToListAsync(cancellationToken);
        rows.Reverse();

        // Looking at the thread marks it read for me.
        var now = DateTime.UtcNow;
        if (conversation.UserLowId == me) conversation.LowReadAtUtc = now; else conversation.HighReadAtUtc = now;
        await platform.SaveChangesAsync(cancellationToken);

        var dto = (await ToDtosAsync([conversation], new Dictionary<Guid, int>(), cancellationToken))[0];
        return Result<ChatThreadDto>.Success(new ChatThreadDto(dto, rows.Select(ToMessageDto).ToList()));
    }

    private ChatMessageDto ToMessageDto(ChatMessage m) =>
        new(m.Id, m.SenderUserId, m.SenderUserId == Me, m.HiddenAtUtc is null ? m.Body : null, m.HiddenAtUtc is not null, m.CreatedAtUtc);

    public async Task<Result<ChatMessageDto>> SendAsync(Guid conversationId, string body, CancellationToken cancellationToken)
    {
        var me = Me;
        var text = (body ?? string.Empty).Trim();
        if (text.Length == 0)
            return Result<ChatMessageDto>.Failure(["Write a message first."]);
        if (text.Length > ChatMessage.MaxLength)
            return Result<ChatMessageDto>.Failure([$"A message is limited to {ChatMessage.MaxLength} characters."]);

        var conversation = await platform.ChatConversations.FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);
        if (conversation is null || !conversation.Includes(me))
            return Result<ChatMessageDto>.NotFound("Conversation not found.");
        var other = conversation.Other(me);
        if (!await MayMessageAsync(conversation.OrganizationId, me, other, cancellationToken))
            return Result<ChatMessageDto>.Failure(ResultErrorType.Forbidden, "You can't message this person any more.");

        var now = DateTime.UtcNow;
        var since = now - TimeSpan.FromMinutes(Math.Max(1, options.Value.WindowMinutes));
        if (await platform.ChatMessages.CountAsync(m => m.SenderUserId == me && m.CreatedAtUtc > since, cancellationToken) >= Math.Max(1, options.Value.MessagesPerWindow))
            return Result<ChatMessageDto>.Failure(ResultErrorType.TooManyRequests, "You are sending messages too fast. Wait a few minutes.");

        var otherReadAt = conversation.UserLowId == other ? conversation.LowReadAtUtc : conversation.HighReadAtUtc;
        var otherHadUnread = conversation.LastSenderUserId == me && conversation.LastMessageAtUtc is { } lastAt && (otherReadAt is null || lastAt > otherReadAt);

        var message = new ChatMessage { ConversationId = conversationId, SenderUserId = me, Body = text, CreatedAtUtc = now };
        platform.ChatMessages.Add(message);
        conversation.LastMessageAtUtc = now;
        conversation.LastSenderUserId = me;
        conversation.LastMessagePreview = text.Length <= 120 ? text : text[..120] + "…";
        if (conversation.UserLowId == me) conversation.LowReadAtUtc = now; else conversation.HighReadAtUtc = now;
        await platform.SaveChangesAsync(cancellationToken);

        // One notification per run of unread messages, so a long burst doesn't flood the bell.
        if (!otherHadUnread)
        {
            var senderName = await platform.Users.AsNoTracking().Where(u => u.Id == me).Select(u => string.IsNullOrEmpty(u.FullName) ? u.UserName : u.FullName).FirstOrDefaultAsync(cancellationToken);
            await notifier.NotifyAsync(new OutgoingNotification([other], conversation.OrganizationId, NotificationType.Message,
                senderName ?? string.Empty, conversation.LastMessagePreview!, $"/chat/{conversationId}", false), cancellationToken);
        }
        return Result<ChatMessageDto>.Success(ToMessageDto(message));
    }

    // ---------- Reports and moderation ----------

    public async Task<Result> ReportAsync(Guid messageId, string reason, CancellationToken cancellationToken)
    {
        var me = Me;
        var text = (reason ?? string.Empty).Trim();
        if (text.Length < 3 || text.Length > ChatReport.MaxReasonLength)
            return Result.Failure([$"Tell us what is wrong, in 3 to {ChatReport.MaxReasonLength} characters."]);

        var message = await platform.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken);
        var conversation = message is null ? null : await platform.ChatConversations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == message.ConversationId, cancellationToken);
        if (message is null || conversation is null || !conversation.Includes(me) || message.SenderUserId == me)
            return Result<bool>.NotFound("Message not found.");
        if (await platform.ChatReports.AnyAsync(r => r.MessageId == messageId && r.ReporterUserId == me, cancellationToken))
            return Result<bool>.Conflict("You already reported this message.");

        platform.ChatReports.Add(new ChatReport { MessageId = messageId, ConversationId = conversation.Id, ReporterUserId = me, Reason = text });
        await platform.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("chat.report", me, message.SenderUserId, conversation.OrganizationId, $"message={messageId}", cancellationToken);
        return Result.Success();
    }

    public async Task<IReadOnlyList<ChatReportDto>> ListReportsAsync(bool openOnly, CancellationToken cancellationToken)
    {
        var reports = await platform.ChatReports.AsNoTracking()
            .Where(r => !openOnly || r.ResolvedAtUtc == null)
            .OrderByDescending(r => r.CreatedAtUtc).Take(100).ToListAsync(cancellationToken);
        if (reports.Count == 0)
            return [];

        var conversationIds = reports.Select(r => r.ConversationId).Distinct().ToList();
        var conversations = await platform.ChatConversations.AsNoTracking().Where(c => conversationIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        var messages = await platform.ChatMessages.AsNoTracking().Where(m => conversationIds.Contains(m.ConversationId)).ToListAsync(cancellationToken);
        var userIds = reports.Select(r => r.ReporterUserId).Concat(messages.Select(m => m.SenderUserId)).Distinct().ToList();
        var names = await platform.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, Name = string.IsNullOrEmpty(u.FullName) ? u.UserName : u.FullName }).ToDictionaryAsync(u => u.Id, u => u.Name ?? string.Empty, cancellationToken);
        var orgIds = conversations.Values.Select(c => c.OrganizationId).Distinct().ToList();
        var orgNames = await platform.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, cancellationToken);

        // Seeing private messages is exceptional: the view itself is audited.
        await audit.WriteAsync("chat.reports.view", currentUser.UserId, null, null, $"reports={reports.Count}", cancellationToken);

        return reports.Select(r =>
        {
            var thread = messages.Where(m => m.ConversationId == r.ConversationId).OrderBy(m => m.CreatedAtUtc).ToList();
            var index = thread.FindIndex(m => m.Id == r.MessageId);
            var from = Math.Max(0, index - 4);
            var context = thread.Skip(from).Take(9).Select(m => new ChatReportLineDto(m.Id, names.GetValueOrDefault(m.SenderUserId, string.Empty), m.Body, m.CreatedAtUtc, m.Id == r.MessageId, m.HiddenAtUtc is not null)).ToList();
            var org = conversations.TryGetValue(r.ConversationId, out var c) ? orgNames.GetValueOrDefault(c.OrganizationId, string.Empty) : string.Empty;
            return new ChatReportDto(r.Id, r.MessageId, r.ConversationId, org, names.GetValueOrDefault(r.ReporterUserId, string.Empty), r.Reason, r.CreatedAtUtc,
                r.ResolvedAtUtc is not null, r.MessageHidden, context);
        }).ToList();
    }

    public async Task<Result> ResolveAsync(Guid reportId, bool hideMessage, CancellationToken cancellationToken)
    {
        var report = await platform.ChatReports.FirstOrDefaultAsync(r => r.Id == reportId, cancellationToken);
        if (report is null)
            return Result<bool>.NotFound("Report not found.");
        if (report.ResolvedAtUtc is not null)
            return Result<bool>.Conflict("This report is already closed.");

        var now = DateTime.UtcNow;
        report.ResolvedAtUtc = now;
        report.ResolvedByUserId = currentUser.UserId;
        report.MessageHidden = hideMessage;
        if (hideMessage)
        {
            var message = await platform.ChatMessages.FirstOrDefaultAsync(m => m.Id == report.MessageId, cancellationToken);
            if (message is not null && message.HiddenAtUtc is null)
                (message.HiddenAtUtc, message.HiddenByUserId) = (now, currentUser.UserId);
        }
        await platform.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("chat.report.resolve", currentUser.UserId, null, null, $"report={reportId} hidden={hideMessage}", cancellationToken);
        return Result.Success();
    }
}
