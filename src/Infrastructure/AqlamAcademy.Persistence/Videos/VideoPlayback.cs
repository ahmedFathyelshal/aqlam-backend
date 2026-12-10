using AqlamAcademy.Application.Features.Teacher.Videos;
using AqlamAcademy.Domain.Courses;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>Turns a lesson's uploaded video into a short-lived signed playback link (the storage address is never sent to students).</summary>
public class VideoPlayback(IVideoStorage storage, IOptions<VideoOptions> options)
{
    public async Task<string?> UrlAsync(TenantDbContext tenant, Guid? videoAssetId, CancellationToken cancellationToken)
    {
        if (videoAssetId is not { } id)
            return null;
        var asset = await tenant.VideoAssets.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id && v.Status == VideoStatus.Ready, cancellationToken);
        return asset is null ? null : storage.CreatePlaybackUrl(asset.StorageKey, asset.ContentType, TimeSpan.FromMinutes(options.Value.PlaybackMinutes));
    }
}
