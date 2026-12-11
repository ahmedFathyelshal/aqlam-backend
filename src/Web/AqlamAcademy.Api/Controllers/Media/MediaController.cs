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
public class MediaController(IServiceProvider services, IOptions<VideoOptions> options) : ControllerBase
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
