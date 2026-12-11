namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>
/// Settings section "Videos". Provider "Local" keeps files in a folder (development and tests); "S3" uses any S3-compatible
/// bucket (Cloudflare R2, AWS S3, MinIO). Keys are read from configuration or environment variables, never committed.
/// </summary>
public class VideoOptions
{
    public const string SectionName = "Videos";
    public const string Local = "Local";
    public const string S3 = "S3";

    public string Provider { get; set; } = Local;
    public int MaxUploadMegabytes { get; set; } = 2048;
    /// <summary>How long an upload address works.</summary>
    public int UploadMinutes { get; set; } = 120;
    /// <summary>How long a playback link works; the player asks for a new one with every lesson it opens.</summary>
    public int PlaybackMinutes { get; set; } = 240;
    /// <summary>Folder for the Local provider; relative paths are under the application's content root.</summary>
    /// <summary>Lets the Local provider run outside development (a single server with a persistent disk). Off by default.</summary>
    public bool AllowLocalStorage { get; set; }
    public string LocalPath { get; set; } = "App_Data/videos";

    public string ServiceUrl { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string Region { get; set; } = "auto";

    /// <summary>Largest lesson attachment (PDF, Office document, image).</summary>
    public int MaxFileMegabytes { get; set; } = 100;
    /// <summary>How long a link to an attachment works; it is made when the learner opens the lesson.</summary>
    public int FileLinkMinutes { get; set; } = 30;

    /// <summary>Path of the ffmpeg program used to prepare encrypted streams (installed on the server; see docs/operations.md).</summary>
    public string FfmpegPath { get; set; } = "ffmpeg";
    /// <summary>
    /// When true (default), students only watch the encrypted stream: a video whose stream is not ready yet shows
    /// "being prepared" instead of falling back to the downloadable file. Turn off only for development without ffmpeg.
    /// </summary>
    public bool RequireStreaming { get; set; } = true;
    /// <summary>How long a stream token (playlist and key) works; the player gets a new one with every lesson it opens.</summary>
    public int StreamMinutes { get; set; } = 180;
    /// <summary>A token may fetch the key this many times; the player needs it once, so repeats suggest sharing.</summary>
    public int MaxKeyFetchesPerToken { get; set; } = 10;
    public int MaxStreamHeight { get; set; } = 720;
    public int SegmentSeconds { get; set; } = 6;
    public int TranscodeTimeoutMinutes { get; set; } = 90;

    public long MaxFileBytes => MaxFileMegabytes * 1024L * 1024L;
    public long MaxBytes => MaxUploadMegabytes * 1024L * 1024L;
    public static readonly string[] AllowedTypes = ["video/mp4", "video/webm"];

    /// <summary>Attachment types and the extension each is stored under. No web pages, scripts, SVG or archives.</summary>
    public static readonly IReadOnlyDictionary<string, string> AllowedFileTypes = new Dictionary<string, string>
    {
        ["application/pdf"] = ".pdf",
        ["application/msword"] = ".doc",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/vnd.ms-powerpoint"] = ".ppt",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
        ["application/vnd.ms-excel"] = ".xls",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["text/plain"] = ".txt",
    };
}
