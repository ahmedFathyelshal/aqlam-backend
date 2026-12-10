using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Teacher.Videos;
using AqlamAcademy.Domain.Courses;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>
/// The organization's videos. Uploading takes three steps so large files never pass through the API: ask for an upload
/// address, send the file to it, then confirm. Only a confirmed video (the stored file exists) can be put in a lesson.
/// </summary>
public class VideoLibrary(
    TenantDbContext tenant,
    IVideoStorage storage,
    ICurrentUserService currentUser,
    ICurrentOrganization currentOrganization,
    IAuditLog audit,
    IHostEnvironment environment,
    IOptions<VideoOptions> options) : IVideoLibrary
{
    private readonly VideoOptions _options = options.Value;

    public async Task<Result<VideoUploadDto>> BeginUploadAsync(string fileName, string contentType, long sizeBytes, CancellationToken cancellationToken)
    {
        if (currentOrganization.OrganizationId is not { } orgId)
            return Result<VideoUploadDto>.NotFound("Organization not found.");
        // A folder on the server is lost on redeploy: outside development, uploads wait for a real bucket.
        if (storage is LocalVideoStorage && !environment.IsDevelopment() && !_options.AllowLocalStorage)
            return Result<VideoUploadDto>.Failure(["Video uploads are not set up yet on this server. Ask the platform administrator to connect video storage."]);
        contentType = contentType.Trim().ToLowerInvariant();
        if (!VideoOptions.AllowedTypes.Contains(contentType))
            return Result<VideoUploadDto>.Failure(["Upload an MP4 or WebM video."]);
        if (sizeBytes <= 0)
            return Result<VideoUploadDto>.Failure(["The file is empty."]);
        if (sizeBytes > _options.MaxBytes)
            return Result<VideoUploadDto>.Failure([$"The video is larger than the {_options.MaxUploadMegabytes} MB limit."]);

        var asset = new VideoAsset
        {
            FileName = CleanName(fileName),
            ContentType = contentType,
            SizeBytes = sizeBytes,
            UploadedByUserId = currentUser.UserId,
        };
        // The extension keeps players and browsers happy; the id keeps the key unguessable and unique.
        asset.StorageKey = $"videos/{orgId:N}/{asset.Id:N}{(contentType == "video/webm" ? ".webm" : ".mp4")}";
        tenant.VideoAssets.Add(asset);
        await tenant.SaveChangesAsync(cancellationToken);

        var target = storage.CreateUploadTarget(asset.StorageKey, contentType, sizeBytes, TimeSpan.FromMinutes(_options.UploadMinutes));
        return Result<VideoUploadDto>.Success(new VideoUploadDto(asset.Id, target.Method, target.Url, target.Headers, _options.MaxBytes));
    }

    public async Task<Result<VideoDto>> CompleteAsync(Guid videoId, CancellationToken cancellationToken)
    {
        var asset = await tenant.VideoAssets.FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken);
        if (asset is null)
            return Result<VideoDto>.NotFound("Video not found.");
        if (asset.Status == VideoStatus.Ready)
            return Result<VideoDto>.Success(ToDto(asset));

        var stored = await storage.StatAsync(asset.StorageKey, cancellationToken);
        if (stored is null)
            return Result<VideoDto>.Conflict("The file has not arrived yet. Wait for the upload to finish.");
        if (stored.SizeBytes <= 0 || stored.SizeBytes > _options.MaxBytes)
        {
            await storage.DeleteAsync(asset.StorageKey, cancellationToken);
            return Result<VideoDto>.Failure(["The uploaded file is empty or too large."]);
        }

        asset.SizeBytes = stored.SizeBytes;
        asset.Status = VideoStatus.Ready;
        asset.LastModifiedAtUtc = DateTime.UtcNow;
        await tenant.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("video.upload", currentUser.UserId, null, currentOrganization.OrganizationId, $"Uploaded video {asset.FileName} ({asset.SizeBytes} bytes).", cancellationToken);
        return Result<VideoDto>.Success(ToDto(asset));
    }

    public async Task<Result<VideoDto>> GetAsync(Guid videoId, CancellationToken cancellationToken)
    {
        var asset = await tenant.VideoAssets.AsNoTracking().FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken);
        return asset is null ? Result<VideoDto>.NotFound("Video not found.") : Result<VideoDto>.Success(ToDto(asset));
    }

    public async Task<Result<bool>> DeleteAsync(Guid videoId, CancellationToken cancellationToken)
    {
        var asset = await tenant.VideoAssets.FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken);
        if (asset is null)
            return Result<bool>.NotFound("Video not found.");
        if (await tenant.CourseLessons.AnyAsync(l => l.VideoAssetId == videoId, cancellationToken))
            return Result<bool>.Conflict("This video is used by a lesson. Remove it from the lesson first.");

        await storage.DeleteAsync(asset.StorageKey, cancellationToken);
        tenant.VideoAssets.Remove(asset);
        await tenant.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("video.delete", currentUser.UserId, null, currentOrganization.OrganizationId, $"Deleted video {asset.FileName}.", cancellationToken);
        return Result<bool>.Success(true);
    }

    private static VideoDto ToDto(VideoAsset a) => new(a.Id, a.FileName, a.SizeBytes, a.Status.ToString());

    private static string CleanName(string name)
    {
        var clean = Path.GetFileName(name.Trim());
        clean = new string(clean.Where(c => !char.IsControl(c)).ToArray());
        return clean.Length == 0 ? "video" : clean.Length > 200 ? clean[..200] : clean;
    }
}
