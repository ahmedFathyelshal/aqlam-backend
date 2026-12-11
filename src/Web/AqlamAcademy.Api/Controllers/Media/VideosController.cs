using AqlamAcademy.Api.Infrastructure;
using AqlamAcademy.Api.Infrastructure.Authorization;
using AqlamAcademy.Application.Common.Authorization;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Teacher.Videos;
using Microsoft.AspNetCore.Mvc;

namespace AqlamAcademy.Api.Controllers.Media;

/// <summary>Teachers' video uploads: ask for an upload address, send the file straight to the storage, confirm.</summary>
[Route("api/orgs/{org}/videos")]
[Route("api/videos")]
[ApiController]
[HasPermission(Permissions.CoursesEdit)]
public class VideosController(IVideoLibrary videos) : ControllerBase
{
    public record BeginUploadRequest(string? FileName, string? ContentType, long SizeBytes);

    [HttpPost]
    public async Task<IActionResult> Begin([FromBody] BeginUploadRequest body, CancellationToken cancellationToken) =>
        ToActionResult(await videos.BeginUploadAsync(body.FileName ?? "video", body.ContentType ?? string.Empty, body.SizeBytes, cancellationToken));

    /// <summary>Lesson attachments (PDF, Office, images) use the same three steps; confirm with the same complete address.</summary>
    [HttpPost("files")]
    public async Task<IActionResult> BeginFile([FromBody] BeginUploadRequest body, CancellationToken cancellationToken) =>
        ToActionResult(await videos.BeginFileUploadAsync(body.FileName ?? "file", body.ContentType ?? string.Empty, body.SizeBytes, cancellationToken));

    [HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, CancellationToken cancellationToken) =>
        ToActionResult(await videos.CompleteAsync(id, cancellationToken));

    /// <summary>Asks again for the encrypted stream of a video whose preparation failed.</summary>
    [HttpPost("{id:guid}/stream")]
    public async Task<IActionResult> PrepareStream(Guid id, CancellationToken cancellationToken) =>
        ToActionResult(await videos.PrepareStreamAsync(id, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        ToActionResult(await videos.GetAsync(id, cancellationToken));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
        ToActionResult(await videos.DeleteAsync(id, cancellationToken));

    private IActionResult ToActionResult(Result result) => result.Succeeded ? Ok(result) : this.ToFailureResult(result);
}
