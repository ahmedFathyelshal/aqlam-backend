using AqlamAcademy.Application.Common.Models;

namespace AqlamAcademy.Application.Features.Teacher.Videos;

/// <summary>Where the browser sends the file: a PUT with the given headers, straight to the storage.</summary>
public record VideoUploadDto(Guid VideoId, string Method, string Url, IReadOnlyDictionary<string, string> Headers, long MaxBytes);

public record VideoDto(Guid Id, string FileName, long SizeBytes, string Status, string StreamStatus = "None");

public record StoredObject(long SizeBytes);

/// <summary>An object store for course videos: the platform's own bucket (S3-compatible) or a folder on disk for development.</summary>
public interface IVideoStorage
{
    /// <summary>A short-lived address the browser uploads the file to.</summary>
    VideoUploadTarget CreateUploadTarget(string key, string contentType, long sizeBytes, TimeSpan lifetime);
    /// <summary>Null when nothing was uploaded under that key.</summary>
    Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken);
    /// <summary>A short-lived address a signed-in learner plays the video from (supports seeking).</summary>
    /// <summary>With <paramref name="attachmentName"/> the browser saves the file under that name; without it, it shows it in place.</summary>
    string CreatePlaybackUrl(string key, string contentType, TimeSpan lifetime, string? attachmentName = null);
    Task DeleteAsync(string key, CancellationToken cancellationToken);
    /// <summary>Reads a stored object (the transcoder reads the uploaded video; the playlist is read to be served).</summary>
    Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken);
    /// <summary>Stores a file made on the server (the encrypted segments).</summary>
    Task PutFileAsync(string key, string path, string contentType, CancellationToken cancellationToken);
}

public record VideoUploadTarget(string Method, string Url, IReadOnlyDictionary<string, string> Headers);

/// <summary>Teachers' video library of the current organization.</summary>
public interface IVideoLibrary
{
    Task<Result<VideoUploadDto>> BeginUploadAsync(string fileName, string contentType, long sizeBytes, CancellationToken cancellationToken);
    /// <summary>Starts the upload of a lesson attachment (PDF, Office document or image).</summary>
    Task<Result<VideoUploadDto>> BeginFileUploadAsync(string fileName, string contentType, long sizeBytes, CancellationToken cancellationToken);
    Task<Result<VideoDto>> CompleteAsync(Guid videoId, CancellationToken cancellationToken);
    /// <summary>Asks again for the encrypted stream of a video whose preparation failed or never started.</summary>
    Task<Result<VideoDto>> PrepareStreamAsync(Guid videoId, CancellationToken cancellationToken);
    Task<Result<VideoDto>> GetAsync(Guid videoId, CancellationToken cancellationToken);
    /// <summary>Removes an unused video (one no lesson points at) from the library and the storage.</summary>
    Task<Result<bool>> DeleteAsync(Guid videoId, CancellationToken cancellationToken);
}
