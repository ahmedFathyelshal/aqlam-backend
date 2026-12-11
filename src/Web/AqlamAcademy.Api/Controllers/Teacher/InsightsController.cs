using AqlamAcademy.Api.Infrastructure;
using AqlamAcademy.Api.Infrastructure.Authorization;
using AqlamAcademy.Application.Common.Authorization;
using AqlamAcademy.Application.Features.Teacher.Insights;
using Microsoft.AspNetCore.Mvc;

namespace AqlamAcademy.Api.Controllers.Teacher;

/// <summary>Teacher insights: engagement, students at risk, where lessons lose people, and revenue by month.</summary>
[ApiController]
[Route("api/orgs/{org}/insights")]
[Route("api/insights")]
public class InsightsController(IInsightsService insights) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.CoursesView)]
    public async Task<IActionResult> Get([FromQuery] int? threshold, CancellationToken cancellationToken)
    {
        var result = await insights.GetAsync(threshold, cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    [HttpGet("courses/{id:guid}")]
    [HasPermission(Permissions.CoursesView)]
    public async Task<IActionResult> Course(Guid id, CancellationToken cancellationToken)
    {
        var result = await insights.GetCourseAsync(id, cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    [HttpGet("revenue")]
    [HasPermission(Permissions.FinanceView)]
    public async Task<IActionResult> Revenue(CancellationToken cancellationToken)
    {
        var result = await insights.GetRevenueAsync(cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }
}
