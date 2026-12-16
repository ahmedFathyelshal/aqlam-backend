using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Features.Communication;
using AqlamAcademy.Domain.Communication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Messaging;

public class PushOptions
{
    public const string SectionName = "Push";

    /// <summary>VAPID keys (generate once with <c>web-push generate-vapid-keys</c> or WebPush's VapidHelper). Empty = push is off.</summary>
    public string? PublicKey { get; set; }
    public string? PrivateKey { get; set; }
    /// <summary>A contact for the browser vendors, e.g. mailto:support@your-domain.</summary>
    public string Subject { get; set; } = "mailto:support@aqlam.local";

    public bool Enabled => !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey);
}

public record PushMessage(IReadOnlyCollection<Guid> UserIds, string Title, string Body, string? Link);

/// <summary>Sends one payload to one browser. Returns false when the browser says the subscription is gone.</summary>
public interface IPushGateway
{
    Task<bool> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken cancellationToken);
}

public class WebPushGateway(IOptions<PushOptions> options, ILogger<WebPushGateway> logger) : IPushGateway
{
    public async Task<bool> SendAsync(PushSubscription subscription, string payloadJson, CancellationToken cancellationToken)
    {
        var o = options.Value;
        using var client = new WebPush.WebPushClient();
        try
        {
            await client.SendNotificationAsync(
                new WebPush.PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth), payloadJson, new WebPush.VapidDetails(o.Subject, o.PublicKey, o.PrivateKey), cancellationToken);
            return true;
        }
        catch (WebPush.WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (WebPush.WebPushException ex)
        {
            logger.LogWarning("Push to one browser failed: {Status}", ex.StatusCode);
            return true; // keep the subscription; it may be a passing problem
        }
    }
}

/// <summary>In-memory queue so requests never wait on browser vendors. A push lost on restart still exists as a bell notification.</summary>
public class PushQueue
{
    private readonly Channel<PushMessage> _channel = Channel.CreateBounded<PushMessage>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(PushMessage message) => _channel.Writer.TryWrite(message);
    public IAsyncEnumerable<PushMessage> ReadAllAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAllAsync(cancellationToken);
}

public class PushDispatcher(PushQueue queue, IServiceScopeFactory scopes, ILogger<PushDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await DeliverAsync(message, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not deliver push");
            }
        }
    }

    public async Task DeliverAsync(PushMessage message, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var platform = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var gateway = scope.ServiceProvider.GetRequiredService<IPushGateway>();

        var subscriptions = await platform.PushSubscriptions
            .Where(s => message.UserIds.Contains(s.UserId))
            .ToListAsync(cancellationToken);
        if (subscriptions.Count == 0)
            return;

        var payload = JsonSerializer.Serialize(new { title = message.Title, body = message.Body, link = message.Link },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var gone = new List<PushSubscription>();
        foreach (var s in subscriptions)
            if (!await gateway.SendAsync(s, payload, cancellationToken))
                gone.Add(s);

        if (gone.Count > 0)
        {
            platform.PushSubscriptions.RemoveRange(gone);
            await platform.SaveChangesAsync(cancellationToken);
        }
    }
}

public class PushRegistry(ApplicationDbContext platform, ICurrentUserService currentUser, IOptions<PushOptions> options) : IPushRegistry
{
    public string? PublicKey => options.Value.Enabled ? options.Value.PublicKey : null;

    public async Task<Result<bool>> SubscribeAsync(string endpoint, string p256dh, string auth, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
            return Result<bool>.Failure(new[] { "Push notifications are not set up on this server." });
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || endpoint.Length > 2000
            || string.IsNullOrWhiteSpace(p256dh) || p256dh.Length > 200 || string.IsNullOrWhiteSpace(auth) || auth.Length > 100)
            return Result<bool>.Failure(new[] { "That browser subscription is not valid." });

        var userId = currentUser.UserId;
        var existing = await platform.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == endpoint, cancellationToken);
        if (existing is null)
            platform.PushSubscriptions.Add(new PushSubscription { UserId = userId, Endpoint = endpoint, P256dh = p256dh, Auth = auth });
        else
        {
            existing.UserId = userId;
            existing.P256dh = p256dh;
            existing.Auth = auth;
        }
        await platform.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<PushPreferencesDto> GetPreferencesAsync(CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var muted = await platform.PushPreferences.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.MutedTypes).FirstOrDefaultAsync(cancellationToken);
        return Describe(muted);
    }

    public async Task<Result<PushPreferencesDto>> SetPreferencesAsync(IReadOnlyCollection<string> mutedTypes, CancellationToken cancellationToken)
    {
        var mask = 0;
        foreach (var name in mutedTypes)
        {
            if (!Enum.TryParse<NotificationType>(name, out var type) || !Enum.IsDefined(type))
                return Result<PushPreferencesDto>.Failure(new[] { "Unknown notification type." });
            mask |= PushPreference.Bit(type);
        }

        var userId = currentUser.UserId;
        var row = await platform.PushPreferences.FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken);
        if (row is null)
            platform.PushPreferences.Add(new PushPreference { UserId = userId, MutedTypes = mask });
        else
            row.MutedTypes = mask;
        await platform.SaveChangesAsync(cancellationToken);
        return Result<PushPreferencesDto>.Success(Describe(mask));
    }

    private static PushPreferencesDto Describe(int muted) =>
        new(Enum.GetValues<NotificationType>().Select(t => new PushTypePreferenceDto(t.ToString(), (muted & PushPreference.Bit(t)) == 0)).ToList());

    public async Task<Result<bool>> UnsubscribeAsync(string endpoint, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        await platform.PushSubscriptions.Where(s => s.Endpoint == endpoint && s.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        return Result<bool>.Success(true);
    }
}
