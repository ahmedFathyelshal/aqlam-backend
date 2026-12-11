using AqlamAcademy.Application.Features.Teacher.Videos;
using AqlamAcademy.Domain.Courses;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>What a viewer is given for a lesson video: an encrypted-stream address, a file address (fallback), or "being prepared".</summary>
public sealed record HostedPlayback(string? Url, bool Streaming, bool Preparing);

/// <summary>
/// Turns a lesson's uploaded video into something a viewer may play. Preferred: an encrypted stream, reached through a
/// short-lived token. The uploaded file itself is only linked when streaming is not required (development without ffmpeg).
/// The storage address is never sent to students.
/// </summary>
public class VideoPlayback(IVideoStorage storage, IOptions<VideoOptions> options, StreamTokens tokens, HlsTranscoder transcoder, HlsQueue queue)
{
    public async Task<HostedPlayback?> PlayAsync(TenantDbContext tenant, Guid organizationId, Guid? videoAssetId, Guid? viewerId, CancellationToken cancellationToken)
    {
        if (videoAssetId is not { } id)
            return null;
        var asset = await tenant.VideoAssets.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id && v.Kind == MediaKind.Video && v.Status == VideoStatus.Ready, cancellationToken);
        if (asset is null)
            return null;

        if (asset.StreamStatus == StreamStatus.Ready && asset.StreamKey is not null)
        {
            var token = tokens.Create(HlsTranscoder.PrefixFor(organizationId, asset.Id), transcoder.UnprotectKey(asset.StreamKey), viewerId);
            return new HostedPlayback($"/api/media/hls/{token}/{HlsTranscoder.PlaylistName}", true, false);
        }

        if (!options.Value.RequireStreaming)
            return new HostedPlayback(storage.CreatePlaybackUrl(asset.StorageKey, asset.ContentType, TimeSpan.FromMinutes(options.Value.PlaybackMinutes)), false, false);

        // Not ready: start preparing it once (the first viewer triggers it for videos uploaded before streaming existed).
        if (asset.StreamStatus == StreamStatus.None && await ClaimAsync(tenant, asset.Id, cancellationToken))
            queue.Enqueue(organizationId, asset.Id);
        return new HostedPlayback(null, false, true);
    }

    /// <summary>Marks a video as being prepared; true only for the caller that changed it, so it is queued once.</summary>
    public static async Task<bool> ClaimAsync(TenantDbContext tenant, Guid videoId, CancellationToken cancellationToken) =>
        await tenant.VideoAssets.Where(v => v.Id == videoId && v.StreamStatus == StreamStatus.None)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.StreamStatus, StreamStatus.Processing), cancellationToken) == 1;

    /// <summary>A short-lived link to a lesson attachment; saved under its name when the teacher allows downloads, shown in place otherwise.</summary>
    public async Task<string?> FileUrlAsync(TenantDbContext tenant, Guid fileAssetId, bool downloadable, CancellationToken cancellationToken)
    {
        var asset = await tenant.VideoAssets.AsNoTracking().FirstOrDefaultAsync(v => v.Id == fileAssetId && v.Kind == MediaKind.File && v.Status == VideoStatus.Ready, cancellationToken);
        return asset is null ? null : storage.CreatePlaybackUrl(asset.StorageKey, asset.ContentType, TimeSpan.FromMinutes(options.Value.FileLinkMinutes), downloadable ? asset.FileName : null);
    }
}
