using AqlamAcademy.Application.Features.Teacher.Videos;
using Microsoft.Extensions.Caching.Memory;
using AqlamAcademy.Infrastructure.Persistence.Videos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Api.Controllers.Media;

/// <summary>
/// Upload and playback addresses of the Local video storage (development and tests). With an S3-compatible bucket these
/// routes do not exist: the browser talks to the bucket directly. The token in the address is signed and expires.
/// </summary>
[ApiController]
[Route("api/media")]
[AllowAnonymous]
public class MediaController(IServiceProvider services, IOptions<VideoOptions> options, IVideoStorage videoStorage, StreamTokens streamTokens, Microsoft.Extensions.Caching.Memory.IMemoryCache cache, MediaWatch watch) : ControllerBase
{
    private LocalVideoStorage? Storage => services.GetService(typeof(LocalVideoStorage)) as LocalVideoStorage;

    [HttpPut("upload/{token}")]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> Upload(string token, CancellationToken cancellationToken)
    {
        var storage = Storage;
        var grant = storage?.Read(LocalVideoStorage.UploadPurposeName, token);
        if (storage is null || grant is null)
            return NotFound();
        if (!string.Equals(Request.ContentType, grant.Value.ContentType, StringComparison.OrdinalIgnoreCase))
            return BadRequest();

        var target = storage.PathOf(grant.Value.Key);
        var partial = target + ".part";
        long written = 0;
        await using (var file = System.IO.File.Create(partial))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
            {
                written += read;
                if (written > options.Value.MaxBytes)
                {
                    file.Close();
                    System.IO.File.Delete(partial);
                    return StatusCode(StatusCodes.Status413PayloadTooLarge);
                }
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }
        System.IO.File.Move(partial, target, overwrite: true);
        return Ok();
    }

    /// <summary>
    /// The playlist of an encrypted stream. Only the holder of a fresh token gets it; the key address and every segment
    /// address in it are rewritten for this viewer. Nothing here shows where the files really are.
    /// </summary>
    [HttpGet("hls/{token}/index.m3u8")]
    public async Task<IActionResult> Playlist(string token, CancellationToken cancellationToken)
    {
        var grant = streamTokens.Read(token);
        if (grant is null)
            return NotFound();
        var life = TimeSpan.FromMinutes(options.Value.StreamMinutes);
        var text = new System.Text.StringBuilder();
        try
        {
            await using var stream = await videoStorage.OpenReadAsync(grant.Prefix + HlsTranscoder.PlaylistName, cancellationToken);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (line.StartsWith("#EXT-X-KEY", StringComparison.Ordinal))
                    line = line.Replace(HlsTranscoder.KeyPlaceholder, $"/api/media/hls/{Uri.EscapeDataString(token)}/key");
                else if (line.Length > 0 && line[0] != '#')
                    line = videoStorage.CreatePlaybackUrl(grant.Prefix + line.Trim(), "video/mp2t", life);
                text.Append(line).Append('\n');
            }
        }
        catch (Exception e) when (e is IOException or Amazon.S3.AmazonS3Exception)
        {
            return NotFound();
        }
        Response.Headers.CacheControl = "private, no-store";
        return Content(text.ToString(), "application/vnd.apple.mpegurl");
    }

    /// <summary>The AES key of a stream. A token fetches it a few times at most: a player needs it once.</summary>
    [HttpGet("hls/{token}/key")]
    public async Task<IActionResult> Key(string token, CancellationToken cancellationToken)
    {
        var grant = streamTokens.Read(token);
        if (grant is null)
            return NotFound();
        var counter = "hls-key:" + System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)).Aggregate("", (s, b) => s + b.ToString("x2"));
        var used = cache.GetOrCreate(counter, e => { e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(options.Value.StreamMinutes); return new int[1]; })!;
        var address = HttpContext.Connection.RemoteIpAddress?.ToString();
        if (Interlocked.Increment(ref used[0]) > options.Value.MaxKeyFetchesPerToken)
        {
            await watch.KeyReplayAsync(grant.ViewerId, grant.Prefix, address, cancellationToken);
            return StatusCode(StatusCodes.Status429TooManyRequests);
        }
        await watch.OpenedAsync(grant.ViewerId, grant.Prefix, address, cancellationToken);
        Response.Headers.CacheControl = "private, no-store";
        return File(grant.Key, "application/octet-stream");
    }

    [HttpGet("play/{token}")]
    public IActionResult Play(string token)
    {
        var storage = Storage;
        var grant = storage?.Read(LocalVideoStorage.PlayPurposeName, token);
        if (storage is null || grant is null)
            return NotFound();
        var path = storage.PathOf(grant.Value.Key);
        if (!System.IO.File.Exists(path))
            return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.ContentDisposition = ContentDispositions.For(grant.Value.AttachmentName);
        Response.Headers.XContentTypeOptions = "nosniff";
        return PhysicalFile(path, grant.Value.ContentType, enableRangeProcessing: true);
    }
}
