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
    IOptions<VideoOptions> options,
    HlsQueue hlsQueue) : IVideoLibrary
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

    public async Task<Result<VideoUploadDto>> BeginFileUploadAsync(string fileName, string contentType, long sizeBytes, CancellationToken cancellationToken)
    {
        if (currentOrganization.OrganizationId is not { } orgId)
            return Result<VideoUploadDto>.NotFound("Organization not found.");
        if (storage is LocalVideoStorage && !environment.IsDevelopment() && !_options.AllowLocalStorage)
            return Result<VideoUploadDto>.Failure(["File uploads are not set up yet on this server. Ask the platform administrator to connect storage."]);
        contentType = contentType.Trim().ToLowerInvariant();
        if (!VideoOptions.AllowedFileTypes.TryGetValue(contentType, out var extension))
            return Result<VideoUploadDto>.Failure(["Upload a PDF, Word, PowerPoint or Excel document, an image (PNG or JPG) or a text file."]);
        if (sizeBytes <= 0)
            return Result<VideoUploadDto>.Failure(["The file is empty."]);
        if (sizeBytes > _options.MaxFileBytes)
            return Result<VideoUploadDto>.Failure([$"The file is larger than the {_options.MaxFileMegabytes} MB limit."]);

        var asset = new VideoAsset { FileName = CleanName(fileName), ContentType = contentType, SizeBytes = sizeBytes, UploadedByUserId = currentUser.UserId, Kind = MediaKind.File };
        asset.StorageKey = $"files/{orgId:N}/{asset.Id:N}{extension}";
        tenant.VideoAssets.Add(asset);
        await tenant.SaveChangesAsync(cancellationToken);

        var target = storage.CreateUploadTarget(asset.StorageKey, contentType, sizeBytes, TimeSpan.FromMinutes(_options.UploadMinutes));
        return Result<VideoUploadDto>.Success(new VideoUploadDto(asset.Id, target.Method, target.Url, target.Headers, _options.MaxFileBytes));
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
        if (stored.SizeBytes <= 0 || stored.SizeBytes > (asset.Kind == MediaKind.File ? _options.MaxFileBytes : _options.MaxBytes))
        {
            await storage.DeleteAsync(asset.StorageKey, cancellationToken);
            return Result<VideoDto>.Failure(["The uploaded file is empty or too large."]);
        }

        asset.SizeBytes = stored.SizeBytes;
        asset.Status = VideoStatus.Ready;
        asset.LastModifiedAtUtc = DateTime.UtcNow;
        await tenant.SaveChangesAsync(cancellationToken);
        if (asset.Kind == MediaKind.Video && await VideoPlayback.ClaimAsync(tenant, asset.Id, cancellationToken))
            hlsQueue.Enqueue(currentOrganization.OrganizationId ?? Guid.Empty, asset.Id);
        await audit.WriteAsync(asset.Kind == MediaKind.File ? "file.upload" : "video.upload", currentUser.UserId, null, currentOrganization.OrganizationId, $"Uploaded {asset.Kind.ToString().ToLowerInvariant()} {asset.FileName} ({asset.SizeBytes} bytes).", cancellationToken);
        return Result<VideoDto>.Success(ToDto(asset));
    }

    public async Task<Result<VideoDto>> PrepareStreamAsync(Guid videoId, CancellationToken cancellationToken)
    {
        var asset = await tenant.VideoAssets.FirstOrDefaultAsync(v => v.Id == videoId && v.Kind == MediaKind.Video, cancellationToken);
        if (asset is null)
            return Result<VideoDto>.NotFound("Video not found.");
        if (asset.Status != VideoStatus.Ready)
            return Result<VideoDto>.Conflict("The video has not finished uploading.");
        if (asset.StreamStatus is StreamStatus.Failed or StreamStatus.Processing)
        {
            asset.StreamStatus = StreamStatus.None;
            await tenant.SaveChangesAsync(cancellationToken);
        }
        if (asset.StreamStatus == StreamStatus.None && await VideoPlayback.ClaimAsync(tenant, asset.Id, cancellationToken))
        {
            hlsQueue.Enqueue(currentOrganization.OrganizationId ?? Guid.Empty, asset.Id);
            asset.StreamStatus = StreamStatus.Processing;
        }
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
        if (await tenant.LessonResources.AnyAsync(r => r.FileAssetId == videoId, cancellationToken))
            return Result<bool>.Conflict("This file is attached to a lesson. Remove it from the lesson first.");

        await storage.DeleteAsync(asset.StorageKey, cancellationToken);
        await DeleteStreamAsync(asset, cancellationToken);
        tenant.VideoAssets.Remove(asset);
        await tenant.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync("video.delete", currentUser.UserId, null, currentOrganization.OrganizationId, $"Deleted video {asset.FileName}.", cancellationToken);
        return Result<bool>.Success(true);
    }

    /// <summary>Removes the encrypted segments (their number is not stored, so they are found from the playlist).</summary>
    private async Task DeleteStreamAsync(VideoAsset asset, CancellationToken cancellationToken)
    {
        if (asset.StreamStatus != StreamStatus.Ready || currentOrganization.OrganizationId is not { } orgId)
            return;
        var prefix = HlsTranscoder.PrefixFor(orgId, asset.Id);
        try
        {
            await using var stream = await storage.OpenReadAsync(prefix + HlsTranscoder.PlaylistName, cancellationToken);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
                if (line.Length > 0 && line[0] != '#')
                    await storage.DeleteAsync(prefix + line.Trim(), cancellationToken);
            await storage.DeleteAsync(prefix + HlsTranscoder.PlaylistName, cancellationToken);
        }
        catch (Exception e) when (e is IOException or Amazon.S3.AmazonS3Exception)
        {
            // Leftover segments are harmless without the key, which goes with the row.
        }
    }

    private static VideoDto ToDto(VideoAsset a) => new(a.Id, a.FileName, a.SizeBytes, a.Status.ToString(), a.StreamStatus.ToString());

    private static string CleanName(string name)
    {
        var clean = Path.GetFileName(name.Trim());
        clean = new string(clean.Where(c => !char.IsControl(c)).ToArray());
        return clean.Length == 0 ? "video" : clean.Length > 200 ? clean[..200] : clean;
    }
}
