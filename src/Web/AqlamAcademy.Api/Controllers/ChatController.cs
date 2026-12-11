using AqlamAcademy.Api.Infrastructure;
using AqlamAcademy.Application.Common.Authorization;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Communication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AqlamAcademy.Api.Controllers;

/// <summary>Chat between staff, students and parents of an organization, plus the moderators' report queue.</summary>
[ApiController]
[Authorize]
public class ChatController(IChatService chat, IChatModerationService moderation, IChatSuggestionService suggestions) : ControllerBase
{
    [HttpGet("api/chat/conversations")]
    public async Task<IActionResult> Inbox(CancellationToken ct) => Ok(Result<ChatInboxDto>.Success(await chat.InboxAsync(ct)));

    [HttpGet("api/chat/unread-count")]
    public async Task<IActionResult> Unread(CancellationToken ct) => Ok(Result<int>.Success(await chat.UnreadTotalAsync(ct)));

    [HttpGet("api/chat/organizations")]
    public async Task<IActionResult> Organizations(CancellationToken ct) => Ok(Result<IReadOnlyList<ChatOrganizationDto>>.Success(await chat.OrganizationsAsync(ct)));

    [HttpGet("api/chat/contacts")]
    public async Task<IActionResult> Contacts([FromQuery] Guid organizationId, [FromQuery] string? q, CancellationToken ct) =>
        Ok(Result<IReadOnlyList<ChatContactDto>>.Success(await chat.ContactsAsync(organizationId, q, ct)));

    [HttpPost("api/chat/conversations")]
    public async Task<IActionResult> Start([FromBody] StartChatRequest request, CancellationToken ct) => Respond(await chat.StartAsync(request, ct));

    [HttpGet("api/chat/conversations/{id:guid}")]
    public async Task<IActionResult> Open(Guid id, [FromQuery] DateTime? after, CancellationToken ct) => Respond(await chat.OpenAsync(id, after, ct));

    [HttpPost("api/chat/conversations/{id:guid}/messages")]
    public async Task<IActionResult> Send(Guid id, [FromBody] SendChatMessageRequest request, CancellationToken ct) => Respond(await chat.SendAsync(id, request.Body, ct));

    /// <summary>Staff only. Needs the school in the route because it reads that school's lessons.</summary>
    [HttpPost("api/orgs/{org}/chat/conversations/{id:guid}/suggest-reply")]
    public async Task<IActionResult> Suggest(Guid id, CancellationToken ct) => Respond(await suggestions.SuggestAsync(id, ct));

    [HttpPost("api/chat/messages/{id:guid}/report")]
    public async Task<IActionResult> Report(Guid id, [FromBody] ReportChatMessageRequest request, CancellationToken ct) => Respond(await chat.ReportAsync(id, request.Reason, ct));

    [HttpGet("api/platform/chat/reports")]
    [Authorize(Roles = PlatformRoles.SuperAdmin)]
    public async Task<IActionResult> Reports([FromQuery] bool openOnly = true, CancellationToken ct = default) =>
        Ok(Result<IReadOnlyList<ChatReportDto>>.Success(await moderation.ListReportsAsync(openOnly, ct)));

    [HttpPost("api/platform/chat/reports/{id:guid}/resolve")]
    [Authorize(Roles = PlatformRoles.SuperAdmin)]
    public async Task<IActionResult> Resolve(Guid id, [FromBody] ResolveChatReportRequest request, CancellationToken ct) => Respond(await moderation.ResolveAsync(id, request.HideMessage, ct));

    private IActionResult Respond(Result result) => result.Succeeded ? Ok(result) : this.ToFailureResult(result);
}
