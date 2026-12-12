using AqlamAcademy.Infrastructure.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Services;

/// <summary>
/// Emails people about chat messages they have not opened. One email per unread run, and it carries only the sender,
/// the organization and a link: the message itself stays inside the app.
/// </summary>
public class UnreadChatMailer(ApplicationDbContext platform, EmailQueue emails, IOptions<ChatOptions> options, IConfiguration configuration)
{
    /// <summary>Older messages are left alone, so switching the email on never mails the whole backlog.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromDays(2);

    /// <returns>How many emails were queued.</returns>
    public async Task<int> SendDueAsync(DateTime now, CancellationToken cancellationToken)
    {
        if (options.Value.UnreadEmailAfterMinutes <= 0)
            return 0;
        var due = now - TimeSpan.FromMinutes(options.Value.UnreadEmailAfterMinutes);
        var oldest = now - Window;

        var waiting = await platform.ChatConversations
            .Where(c => c.LastMessageAtUtc <= due && c.LastMessageAtUtc >= oldest
                        && platform.Organizations.Any(o => o.Id == c.OrganizationId && o.ChatEnabled)
                        && (c.LastSenderUserId == c.UserHighId
                            ? (c.LowReadAtUtc == null || c.LastMessageAtUtc > c.LowReadAtUtc)
                              && (c.LowEmailedAtUtc == null || c.LowReadAtUtc > c.LowEmailedAtUtc)
                            : (c.HighReadAtUtc == null || c.LastMessageAtUtc > c.HighReadAtUtc)
                              && (c.HighEmailedAtUtc == null || c.HighReadAtUtc > c.HighEmailedAtUtc)))
            .OrderBy(c => c.LastMessageAtUtc)
            .Take(200)
            .ToListAsync(cancellationToken);
        if (waiting.Count == 0)
            return 0;

        var userIds = waiting.SelectMany(c => new[] { c.UserLowId, c.UserHighId }).Distinct().ToList();
        var users = await platform.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Email, Name = string.IsNullOrEmpty(u.FullName) ? u.UserName : u.FullName })
            .ToDictionaryAsync(u => u.Id, cancellationToken);
        var orgIds = waiting.Select(c => c.OrganizationId).Distinct().ToList();
        var organizations = await platform.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => o.Name, cancellationToken);
        var baseUrl = (configuration["App:PublicBaseUrl"] ?? configuration["Cors:AllowedOrigins:0"] ?? "http://localhost:4200").TrimEnd('/');

        var messages = new List<EmailMessage>();
        foreach (var conversation in waiting)
        {
            var sender = conversation.LastSenderUserId!.Value;
            var recipient = conversation.Other(sender);
            if (recipient == conversation.UserLowId) conversation.LowEmailedAtUtc = now; else conversation.HighEmailedAtUtc = now;
            if (!users.TryGetValue(recipient, out var to) || string.IsNullOrEmpty(to.Email))
                continue;
            var from = users.GetValueOrDefault(sender)?.Name ?? string.Empty;
            var school = organizations.GetValueOrDefault(conversation.OrganizationId, string.Empty);
            messages.Add(new EmailMessage(to.Email,
                "لديك رسالة جديدة في أقلام · New message on Aqlam",
                $"لديك رسالة لم تقرأها من {from} ({school}).\nYou have an unread message from {from} ({school}).\n\n{baseUrl}/chat/{conversation.Id}"));
        }

        // Marked before queueing: a failed save must not lead to the same email every minute.
        await platform.SaveChangesAsync(cancellationToken);
        messages.ForEach(emails.Enqueue);
        return messages.Count;
    }
}

public class UnreadChatMailerWorker(IServiceScopeFactory scopes, ILogger<UnreadChatMailerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<UnreadChatMailer>().SendDueAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not send the unread-message emails");
            }
        }
    }
}
