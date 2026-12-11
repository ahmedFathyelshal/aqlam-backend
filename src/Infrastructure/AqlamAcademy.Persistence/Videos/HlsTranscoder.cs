using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;
using AqlamAcademy.Application.Features.Teacher.Videos;
using AqlamAcademy.Domain.Courses;
using AqlamAcademy.Infrastructure.Persistence.MultiTenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>Videos waiting to be turned into encrypted streams. In memory: a restart drops the queue, a teacher or the next viewer asks again.</summary>
public sealed class HlsQueue
{
    private readonly Channel<(Guid OrganizationId, Guid VideoId)> _channel = Channel.CreateUnbounded<(Guid, Guid)>();
    public void Enqueue(Guid organizationId, Guid videoId) => _channel.Writer.TryWrite((organizationId, videoId));
    public IAsyncEnumerable<(Guid OrganizationId, Guid VideoId)> ReadAllAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAllAsync(cancellationToken);
}

/// <summary>Runs the queue one video at a time (transcoding is heavy), never throwing out of the loop.</summary>
public sealed class HlsWorker(HlsQueue queue, IServiceScopeFactory scopes, ILogger<HlsWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (organizationId, videoId) in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<HlsTranscoder>().RunAsync(organizationId, videoId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogError(e, "Streaming preparation of video {VideoId} failed unexpectedly.", videoId);
            }
        }
    }
}

/// <summary>
/// Turns an uploaded MP4/WebM into an AES-128 encrypted HLS stream with ffmpeg: a playlist and six-second segments are put
/// in the storage under hls/{org}/{video}/, and the key is kept (protected) in the video's row. The playlist holds a
/// placeholder key address that is replaced, per viewer, when the playlist is served.
/// </summary>
public sealed class HlsTranscoder(
    TenantStores tenants,
    IVideoStorage storage,
    IDataProtectionProvider protection,
    IOptions<VideoOptions> options,
    ILogger<HlsTranscoder> log)
{
    public const string KeyPlaceholder = "KEYURI";
    public const string PlaylistName = "index.m3u8";
    private const string KeyPurpose = "video-stream-key";

    public static string PrefixFor(Guid organizationId, Guid videoId) => $"hls/{organizationId:N}/{videoId:N}/";

    public byte[] UnprotectKey(string protectedKey) => Convert.FromBase64String(protection.CreateProtector(KeyPurpose).Unprotect(protectedKey));

    public async Task RunAsync(Guid organizationId, Guid videoId, CancellationToken cancellationToken)
    {
        await using var tenant = await tenants.OpenAsync(organizationId, cancellationToken);
        if (tenant is null)
            return;
        var asset = await tenant.VideoAssets.FirstOrDefaultAsync(v => v.Id == videoId && v.Kind == MediaKind.Video && v.Status == VideoStatus.Ready, cancellationToken);
        if (asset is null || asset.StreamStatus == StreamStatus.Ready)
            return;

        asset.StreamStatus = StreamStatus.Processing;
        await tenant.SaveChangesAsync(cancellationToken);

        var work = Path.Combine(Path.GetTempPath(), "aqlam-hls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var source = Path.Combine(work, "source" + Path.GetExtension(asset.StorageKey));
            await using (var input = await storage.OpenReadAsync(asset.StorageKey, cancellationToken))
            await using (var file = File.Create(source))
                await input.CopyToAsync(file, cancellationToken);

            var key = RandomNumberGenerator.GetBytes(16);
            var keyFile = Path.Combine(work, "enc.key");
            await File.WriteAllBytesAsync(keyFile, key, cancellationToken);
            var keyInfo = Path.Combine(work, "enc.keyinfo");
            await File.WriteAllTextAsync(keyInfo, $"{KeyPlaceholder}\n{keyFile}\n", cancellationToken);

            var output = Path.Combine(work, "out");
            Directory.CreateDirectory(output);
            await RunFfmpegAsync(source, keyInfo, output, cancellationToken);

            var prefix = PrefixFor(organizationId, videoId);
            var playlist = Path.Combine(output, PlaylistName);
            if (!File.Exists(playlist))
                throw new InvalidOperationException("ffmpeg produced no playlist.");
            foreach (var path in Directory.GetFiles(output).Where(p => p.EndsWith(".ts") || p.EndsWith(".m3u8")))
                await storage.PutFileAsync(prefix + Path.GetFileName(path), path, path.EndsWith(".ts") ? "video/mp2t" : "application/vnd.apple.mpegurl", cancellationToken);

            asset.StreamKey = protection.CreateProtector(KeyPurpose).Protect(Convert.ToBase64String(key));
            asset.StreamStatus = StreamStatus.Ready;
            asset.LastModifiedAtUtc = DateTime.UtcNow;
            await tenant.SaveChangesAsync(cancellationToken);
            log.LogInformation("Video {VideoId} is ready to stream.", videoId);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            log.LogError(e, "Preparing the stream of video {VideoId} failed.", videoId);
            asset.StreamStatus = StreamStatus.Failed;
            await tenant.SaveChangesAsync(CancellationToken.None);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    private async Task RunFfmpegAsync(string source, string keyInfo, string output, CancellationToken cancellationToken)
    {
        var o = options.Value;
        var start = new ProcessStartInfo(o.FfmpegPath) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[]
        {
            "-nostdin", "-y", "-i", source,
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p",
            "-vf", $"scale=-2:'min({o.MaxStreamHeight},ih)'",
            "-c:a", "aac", "-b:a", "128k", "-ac", "2",
            "-force_key_frames", $"expr:gte(t,n_forced*{o.SegmentSeconds})",
            "-f", "hls", "-hls_time", o.SegmentSeconds.ToString(), "-hls_playlist_type", "vod", "-hls_flags", "independent_segments",
            "-hls_key_info_file", keyInfo, "-hls_segment_filename", Path.Combine(output, "seg_%05d.ts"), Path.Combine(output, PlaylistName),
        })
            start.ArgumentList.Add(a);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg could not be started.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(o.TranscodeTimeoutMinutes));
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg exited with {process.ExitCode}: {(await stderr).TakeLast(600).Aggregate("", (s, c) => s + c)}");
    }
}
