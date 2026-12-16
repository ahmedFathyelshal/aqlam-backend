using System.Security.Claims;
using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Api.Infrastructure;
using AqlamAcademy.Api.Infrastructure.DependencyInjection;
using AqlamAcademy.Application.Features.Organizations.Members;
using AqlamAcademy.Application.Features.Communication;
using AqlamAcademy.Application.Features.Parents;
using MediatR;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AqlamAcademy.Api.Controllers;

/// <summary>Platform-level endpoints about the signed-in user (no organization context).</summary>
[ApiController]
[Route("api/me")]
[Authorize]
public class MeController : ControllerBase
{
    private readonly IMembershipService _memberships;
    private readonly ISender _mediator;
    private readonly IPushRegistry _push;

    public MeController(IMembershipService memberships, ISender mediator, IPushRegistry push)
    {
        _memberships = memberships;
        _mediator = mediator;
        _push = push;
    }

    /// <summary>Joins an organization with a join code (e.g. printed on a center's QR poster).</summary>
    [HttpPost("join")]
    [EnableRateLimiting(PresentationDependencyInjection.AuthRateLimitPolicy)] // slows down code guessing
    public async Task<IActionResult> Join([FromBody] JoinOrganizationCommand command, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(command, cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    /// <summary>The user's courses across all organizations, most recently used first.</summary>
    [HttpGet("courses")]
    public async Task<IActionResult> Courses(CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new AqlamAcademy.Application.Features.Learning.GetMyCoursesQuery(), cancellationToken));

    /// <summary>Organizations the user belongs to, with their roles (used for the organization switcher).</summary>
    [HttpGet("memberships")]
    public async Task<ActionResult<Result<IReadOnlyList<MembershipSummaryDto>>>> GetMemberships(CancellationToken cancellationToken)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdValue, out var userId))
            return Unauthorized();

        var memberships = await _memberships.GetUserMembershipsAsync(userId, cancellationToken);
        return Ok(Result<IReadOnlyList<MembershipSummaryDto>>.Success(memberships));
    }

    /// <summary>The user's notifications across organizations, newest first, with the unread count.</summary>
    [HttpGet("notifications")]
    public async Task<IActionResult> Notifications([FromQuery] bool unreadOnly, [FromQuery] int take = 30, CancellationToken cancellationToken = default) =>
        Ok(await _mediator.Send(new ListNotificationsQuery(unreadOnly, take), cancellationToken));

    [HttpPost("notifications/{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new MarkNotificationsReadCommand(id), cancellationToken));

    [HttpPost("notifications/read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new MarkNotificationsReadCommand(null), cancellationToken));

    /// <summary>The key a browser needs to subscribe to push; null when push is not set up.</summary>
    [HttpGet("push/key")]
    public IActionResult PushKey() => Ok(Result<PushKeyDto>.Success(new PushKeyDto(_push.PublicKey)));

    [HttpPost("push/subscriptions")]
    public async Task<IActionResult> PushSubscribe([FromBody] PushSubscriptionRequest request, CancellationToken cancellationToken) =>
        ToActionResult(await _push.SubscribeAsync(request.Endpoint, request.P256dh, request.Auth, cancellationToken));

    /// <summary>Which kinds of notification are pushed to this person's browsers.</summary>
    [HttpGet("push/preferences")]
    public async Task<IActionResult> PushPreferences(CancellationToken cancellationToken) =>
        Ok(Result<PushPreferencesDto>.Success(await _push.GetPreferencesAsync(cancellationToken)));

    [HttpPut("push/preferences")]
    public async Task<IActionResult> SetPushPreferences([FromBody] PushPreferencesRequest request, CancellationToken cancellationToken) =>
        ToActionResult(await _push.SetPreferencesAsync(request.Muted ?? [], cancellationToken));

    [HttpPost("push/unsubscribe")]
    public async Task<IActionResult> PushUnsubscribe([FromBody] PushUnsubscribeRequest request, CancellationToken cancellationToken) =>
        ToActionResult(await _push.UnsubscribeAsync(request.Endpoint, cancellationToken));

    /// <summary>Children linked to the signed-in parent, with the organizations where the parent can follow them.</summary>
    [HttpGet("children")]
    public async Task<IActionResult> Children(CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new MyChildrenQuery(), cancellationToken));

    /// <summary>Links the signed-in user as a parent with the code the school gave the family.</summary>
    [HttpPost("children")]
    [EnableRateLimiting(PresentationDependencyInjection.AuthRateLimitPolicy)] // slows down code guessing
    public async Task<IActionResult> LinkChild([FromBody] RedeemParentInviteCommand command, CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(command, cancellationToken));

    /// <summary>A parent creates their child's account (required under 13) and is linked to it.</summary>
    [HttpPost("children/new")]
    [EnableRateLimiting(PresentationDependencyInjection.AuthRateLimitPolicy)]
    public async Task<IActionResult> CreateChild([FromBody] CreateChildAccountCommand command, [FromServices] ILegalService legal, [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(command, cancellationToken);
        if (result.Succeeded && result.Data is { } child)
            await legal.AcceptCurrentAsync(child.UserId, currentUser.UserId, cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    /// <summary>A student's family code for a parent who will pay or follow them (shows the open code if there is one).</summary>
    [HttpPost("family-invite")]
    public async Task<IActionResult> FamilyInvite(CancellationToken cancellationToken) =>
        ToActionResult(await _mediator.Send(new CreateFamilyInviteCommand(), cancellationToken));

    public record BirthYearRequest(int BirthYear);

    /// <summary>Adds the birth year to an account that has none (accounts made before the age rules). Set once.</summary>
    [HttpPut("birth-year")]
    public async Task<IActionResult> SetBirthYear([FromBody] BirthYearRequest request, [FromServices] IIdentityService identity, [FromServices] ICurrentUserService currentUser)
    {
        if (!Domain.Common.AgeRules.IsValidBirthYear(request.BirthYear, DateTime.UtcNow))
            return BadRequest(Result.Failure(["Enter a valid birth year."]));
        return ToActionResult(await identity.SetBirthYearOnceAsync(currentUser.UserId, request.BirthYear));
    }

    /// <summary>A linked parent sets a temporary password for their child; the child must change it at next sign-in.</summary>
    [HttpPost("children/{childId:guid}/reset-password")]
    [EnableRateLimiting(PresentationDependencyInjection.AuthRateLimitPolicy)]
    public async Task<IActionResult> ResetChildPassword(Guid childId, [FromServices] IPasswordRecoveryService recovery, [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken)
    {
        var result = await recovery.ResetChildPasswordAsync(currentUser.UserId, childId, cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    /// <summary>Whether the user accepted the current terms and privacy texts.</summary>
    [HttpGet("legal")]
    public async Task<IActionResult> LegalStatus([FromServices] ILegalService legal, [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken) =>
        Ok(Result<LegalStatusDto>.Success(await legal.GetStatusAsync(currentUser.UserId, cancellationToken)));

    [HttpPost("legal/accept")]
    public async Task<IActionResult> AcceptLegal([FromServices] ILegalService legal, [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken)
    {
        await legal.AcceptCurrentAsync(currentUser.UserId, null, cancellationToken);
        return Ok(Result.Success());
    }

    public record DataRequestBody(string Type);

    /// <summary>Asks to receive (Export) or delete (Delete) the account's personal data; an administrator handles it.</summary>
    [HttpPost("data-requests")]
    public async Task<IActionResult> CreateDataRequest([FromBody] DataRequestBody body, [FromServices] ILegalService legal, [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken)
    {
        var result = await legal.CreateRequestAsync(currentUser.UserId, body.Type, cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    /// <summary>The account holder downloads a copy of their own data (also completes an open export request).</summary>
    [HttpGet("data-export")]
    public async Task<IActionResult> DataExport([FromServices] IPersonalDataService personalData, [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken)
    {
        var result = await personalData.ExportAsync(currentUser.UserId, currentUser.UserId, cancellationToken);
        return result.Succeeded ? Ok(result) : this.ToFailureResult(result);
    }

    [HttpGet("data-requests")]
    public async Task<IActionResult> MyDataRequests([FromServices] ILegalService legal, [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken) =>
        Ok(Result<IReadOnlyList<DataRequestDto>>.Success(await legal.ListMineAsync(currentUser.UserId, cancellationToken)));

    private IActionResult ToActionResult(Result result) =>
        result.Succeeded ? Ok(result) : this.ToFailureResult(result);
}
