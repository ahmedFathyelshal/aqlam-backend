using AqlamAcademy.Api.Infrastructure;
using AqlamAcademy.Api.Infrastructure.Authorization;
using AqlamAcademy.Application.Common.Authorization;
using AqlamAcademy.Application.Features.Learning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AqlamAcademy.Api.Controllers.Learning;

/// <summary>Al-Musa'id: the teacher's switches (course editors) and the student's questions (enrolled students).</summary>
[ApiController]
public class AiTutorController(IAiTutorService tutor) : ControllerBase
{
    [HttpGet("api/orgs/{org}/courses/{courseId:guid}/ai-settings")]
    [HttpGet("api/courses/{courseId:guid}/ai-settings")]
    [HasPermission(Permissions.CoursesEdit)]
    public async Task<IActionResult> Settings(Guid courseId, CancellationToken ct) => Respond(await tutor.GetSettingsAsync(courseId, ct));

    [HttpPut("api/orgs/{org}/courses/{courseId:guid}/ai-settings")]
    [HttpPut("api/courses/{courseId:guid}/ai-settings")]
    [HasPermission(Permissions.CoursesEdit)]
    public async Task<IActionResult> Save(Guid courseId, [FromBody] SaveAiSettingsRequest request, CancellationToken ct) => Respond(await tutor.SaveSettingsAsync(courseId, request, ct));

    [HttpGet("api/orgs/{org}/learn/courses/{courseId:guid}/ai")]
    [HttpGet("api/learn/courses/{courseId:guid}/ai")]
    [Authorize]
    public async Task<IActionResult> Status(Guid courseId, CancellationToken ct) => Respond(await tutor.GetStatusAsync(courseId, ct));

    [HttpPost("api/orgs/{org}/learn/courses/{courseId:guid}/ai/ask")]
    [HttpPost("api/learn/courses/{courseId:guid}/ai/ask")]
    [Authorize]
    public async Task<IActionResult> Ask(Guid courseId, [FromBody] AskTutorRequest request, CancellationToken ct) => Respond(await tutor.AskAsync(courseId, request, ct));

    [HttpPost("api/orgs/{org}/learn/courses/{courseId:guid}/ai/{queryId:guid}/rating")]
    [HttpPost("api/learn/courses/{courseId:guid}/ai/{queryId:guid}/rating")]
    [Authorize]
    public async Task<IActionResult> Rate(Guid courseId, Guid queryId, [FromBody] RateAnswerRequest request, CancellationToken ct)
    {
        var result = await tutor.RateAsync(courseId, queryId, request.Helpful, ct);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    private IActionResult Respond<T>(AqlamAcademy.Application.Common.Models.Result<T> result) => result.Succeeded ? Ok(result) : this.ToFailureResult(result);
}
