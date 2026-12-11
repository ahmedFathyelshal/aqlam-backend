using System.Collections.Concurrent;
using AqlamAcademy.Application.Common.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>Thresholds for noticing a viewer who is probably sharing an account or copying lessons. Section "MediaWatch".</summary>
public class MediaWatchOptions
{
    public const string SectionName = "MediaWatch";

    public bool Enabled { get; set; } = true;
    /// <summary>One account opening video from more addresses than this within a day is flagged as shared. Home, mobile and school make three.</summary>
    public int MaxAddressesPerDay { get; set; } = 4;
    /// <summary>One account opening more different videos than this within an hour is flagged as copying.</summary>
    public int MaxVideosPerHour { get; set; } = 15;
}

/// <summary>
/// Notices unusual video access and writes it to the audit trail ("media.shared-account", "media.bulk-access",
/// "media.key-replay"). It only records: a person decides what to do. Each kind is written once per viewer per day so a
/// busy account does not flood the trail. The counters live in memory, so a restart forgets them (acceptable for one
/// server; move them to the database if the API is scaled out).
/// </summary>
public sealed class MediaWatch(IServiceScopeFactory scopes, IOptions<MediaWatchOptions> options, ILogger<MediaWatch> logger)
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);
    private readonly ConcurrentDictionary<Guid, Seen> viewers = new();
    private readonly ConcurrentDictionary<(Guid, string), DateTime> reported = new();
    private DateTime lastSweep = DateTime.UtcNow;

    private sealed class Seen
    {
        public readonly object Gate = new();
        public readonly List<(DateTime At, string Address, string Video)> Events = [];
    }

    /// <summary>A viewer's player asked for a stream's key (once per playback). <paramref name="streamPrefix"/> identifies the video.</summary>
    public async Task OpenedAsync(Guid? viewerId, string streamPrefix, string? address, CancellationToken cancellationToken)
    {
        var o = options.Value;
        if (!o.Enabled || viewerId is not { } viewer)
            return;
        var now = DateTime.UtcNow;
        int addresses, videos;
        var seen = viewers.GetOrAdd(viewer, _ => new Seen());
        lock (seen.Gate)
        {
            seen.Events.RemoveAll(e => now - e.At > Day);
            if (seen.Events.Count >= 500)
                seen.Events.RemoveAt(0);
            seen.Events.Add((now, address ?? "?", streamPrefix));
            addresses = seen.Events.Select(e => e.Address).Distinct().Count();
            videos = seen.Events.Where(e => now - e.At <= TimeSpan.FromHours(1)).Select(e => e.Video).Distinct().Count();
        }
        Sweep(now);

        if (addresses > o.MaxAddressesPerDay)
            await ReportAsync(viewer, "media.shared-account", streamPrefix, $"Video opened from {addresses} different addresses in 24 hours (limit {o.MaxAddressesPerDay}). Latest: {address}", now, cancellationToken);
        if (videos > o.MaxVideosPerHour)
            await ReportAsync(viewer, "media.bulk-access", streamPrefix, $"{videos} different videos opened in one hour (limit {o.MaxVideosPerHour}).", now, cancellationToken);
    }

    /// <summary>A token asked for its key more often than any player would: someone is replaying it.</summary>
    public Task KeyReplayAsync(Guid? viewerId, string streamPrefix, string? address, CancellationToken cancellationToken) =>
        !options.Value.Enabled || viewerId is not { } viewer
            ? Task.CompletedTask
            : ReportAsync(viewer, "media.key-replay", streamPrefix, $"A stream key was requested again and again with the same token. Address: {address}", DateTime.UtcNow, cancellationToken);

    private async Task ReportAsync(Guid viewer, string action, string streamPrefix, string details, DateTime now, CancellationToken cancellationToken)
    {
        if (reported.TryGetValue((viewer, action), out var last) && now - last < Day)
            return;
        reported[(viewer, action)] = now;
        try
        {
            using var scope = scopes.CreateScope();
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            await audit.WriteAsync(action, viewer, viewer, OrganizationOf(streamPrefix), details, cancellationToken);
            logger.LogWarning("Suspicious media access {Action} by {Viewer}: {Details}", action, viewer, details);
        }
        catch (Exception ex)
        {
            reported.TryRemove((viewer, action), out _);
            logger.LogError(ex, "Could not record suspicious media access {Action}", action);
        }
    }

    /// <summary>The prefix is "hls/{organization:N}/{video:N}/".</summary>
    private static Guid? OrganizationOf(string streamPrefix)
    {
        var parts = streamPrefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && Guid.TryParseExact(parts[1], "N", out var org) ? org : null;
    }

    private void Sweep(DateTime now)
    {
        if (now - lastSweep < TimeSpan.FromHours(1))
            return;
        lastSweep = now;
        foreach (var (key, at) in reported)
            if (now - at > Day)
                reported.TryRemove(key, out _);
        foreach (var (viewer, seen) in viewers)
            lock (seen.Gate)
                if (seen.Events.Count == 0 || now - seen.Events[^1].At > Day)
                    viewers.TryRemove(viewer, out _);
    }
}
