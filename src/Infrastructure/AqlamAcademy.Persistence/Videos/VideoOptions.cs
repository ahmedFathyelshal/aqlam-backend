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
