using AqlamAcademy.Domain.Common;

namespace AqlamAcademy.Domain.Courses;

public enum VideoStatus
{
    /// <summary>The upload address was handed out; the file has not been confirmed yet.</summary>
    Uploading = 1,
    /// <summary>The file is stored and can be attached to a lesson.</summary>
    Ready = 2
}

/// <summary>Whether the video has been turned into an encrypted stream (HLS) that students watch instead of the uploaded file.</summary>
public enum StreamStatus
{
    None = 0,
    Processing = 1,
    Ready = 2,
    Failed = 3
}

/// <summary>What a stored media object is. Files (PDF, Office, images) are lesson attachments hosted by the platform.</summary>
public enum MediaKind
{
    Video = 1,
    File = 2
}

/// <summary>
/// A video file uploaded by the organization and stored in the platform's object storage (not on a third-party site).
/// A lesson points at it by id; students never see the storage address, only short-lived signed links.
/// </summary>
public class VideoAsset : BaseEntity
{
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    /// <summary>Size announced when the upload started, replaced by the stored size when it is confirmed.</summary>
    public long SizeBytes { get; set; }
    /// <summary>Where the file lives in the storage (never sent to students).</summary>
    public string StorageKey { get; set; } = string.Empty;
    public VideoStatus Status { get; set; } = VideoStatus.Uploading;
    public Guid UploadedByUserId { get; set; }
    /// <summary>Video by default; File for a lesson attachment (same storage, same signed links).</summary>
    public MediaKind Kind { get; set; } = MediaKind.Video;
    public StreamStatus StreamStatus { get; set; } = StreamStatus.None;
    /// <summary>The AES key of the stream, protected by data protection (never sent to the browser except inside a short-lived token's key address).</summary>
    public string? StreamKey { get; set; }
}
