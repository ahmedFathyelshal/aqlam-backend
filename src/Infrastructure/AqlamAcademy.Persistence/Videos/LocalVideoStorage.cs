using AqlamAcademy.Application.Features.Teacher.Videos;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>
/// Development and test storage: files in a folder, reached through the API's own /api/media addresses. The addresses carry
/// a signed, expiring token (data protection), so they behave like the bucket's signed links.
/// </summary>
public class LocalVideoStorage : IVideoStorage
{
    private const string UploadPurpose = "video-upload";
    private const string PlayPurpose = "video-play";
    private readonly string _root;
    private readonly IDataProtectionProvider _protection;

    public LocalVideoStorage(IOptions<VideoOptions> options, IHostEnvironment environment, IDataProtectionProvider protection)
    {
        var path = options.Value.LocalPath;
        _root = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path));
        _protection = protection;
    }

    public VideoUploadTarget CreateUploadTarget(string key, string contentType, long sizeBytes, TimeSpan lifetime) =>
        new("PUT", $"/api/media/upload/{Token(UploadPurpose, key, contentType, lifetime)}", new Dictionary<string, string> { ["Content-Type"] = contentType });

    public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken)
    {
        var file = new FileInfo(PathOf(key));
        return Task.FromResult(file.Exists ? new StoredObject(file.Length) : null);
    }

    public string CreatePlaybackUrl(string key, string contentType, TimeSpan lifetime, string? attachmentName = null) =>
        $"/api/media/play/{Token(PlayPurpose, key, contentType, lifetime, attachmentName)}";

    public Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(new FileStream(PathOf(key), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true));

    public Task PutFileAsync(string key, string path, string contentType, CancellationToken cancellationToken)
    {
        File.Copy(path, PathOf(key), overwrite: true);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    /// <summary>Reads a token made by this storage; null when it is invalid, expired or for another purpose.</summary>
    public (string Key, string ContentType, string? AttachmentName)? Read(string purpose, string token)
    {
        try
        {
            var payload = _protection.CreateProtector(purpose).ToTimeLimitedDataProtector().Unprotect(token);
            var parts = payload.Split('|', 3);
            return parts.Length >= 2 ? (parts[0], parts[1], parts.Length == 3 && parts[2].Length > 0 ? parts[2] : null) : null;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public static string UploadPurposeName => UploadPurpose;
    public static string PlayPurposeName => PlayPurpose;

    /// <summary>Full path of a key, guarded so a key can never point outside the storage folder.</summary>
    public string PathOf(string key)
    {
        var full = Path.GetFullPath(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid storage key.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private string Token(string purpose, string key, string contentType, TimeSpan lifetime, string? attachmentName = null) =>
        Uri.EscapeDataString(_protection.CreateProtector(purpose).ToTimeLimitedDataProtector().Protect($"{key}|{contentType}|{attachmentName}", lifetime));
}
