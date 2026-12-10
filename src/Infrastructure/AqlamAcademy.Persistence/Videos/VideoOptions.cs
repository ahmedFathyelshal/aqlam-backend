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

    public long MaxBytes => MaxUploadMegabytes * 1024L * 1024L;
    public static readonly string[] AllowedTypes = ["video/mp4", "video/webm"];
}
