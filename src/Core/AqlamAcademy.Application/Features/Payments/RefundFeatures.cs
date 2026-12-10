using AqlamAcademy.Application.Common.Models;

namespace AqlamAcademy.Application.Features.Payments;

/// <summary>A payment as the platform admin sees it: who paid what for which course, and whether it was refunded.</summary>
public record AdminPaymentDto(
    Guid Id,
    string Status,
    string CourseTitle,
    decimal Amount,
    string Currency,
    Guid OrganizationId,
    string OrganizationName,
    string OrganizationSlug,
    string StudentName,
    string? PaidByName,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? RefundedAtUtc,
    string? RefundReason);

/// <summary>Platform admin: find payments and give one back. The money returns to the buyer outside the app (the provider's refund).</summary>
public interface IRefundService
{
    /// <summary>Newest first. <paramref name="status"/> and <paramref name="search"/> (course, student or organization) are optional.</summary>
    Task<IReadOnlyList<AdminPaymentDto>> ListAsync(string? status, string? search, CancellationToken cancellationToken);

    /// <summary>
    /// Reverses a succeeded payment: the sale's ledger lines are cancelled by equal and opposite lines, the purchase
    /// access is withdrawn and the buyer is told. A payment is refunded once.
    /// </summary>
    Task<Result<AdminPaymentDto>> RefundAsync(Guid paymentId, string reason, CancellationToken cancellationToken);
}
