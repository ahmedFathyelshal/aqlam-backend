using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Communication;
using AqlamAcademy.Application.Features.Payments;
using AqlamAcademy.Domain.Communication;
using AqlamAcademy.Domain.Learning;
using AqlamAcademy.Domain.Payments;
using Microsoft.EntityFrameworkCore;

namespace AqlamAcademy.Infrastructure.Persistence.Payments;

/// <summary>
/// Refunds (story 46: the ledger must stay correct when a sale is undone). Nothing is deleted or edited: the sale's lines
/// are cancelled by new lines of the opposite sign, so the organization's earnings drop by what it had earned. If it
/// already withdrew that money, its earnings go below zero and later sales pay the difference back.
/// </summary>
public class RefundService(
    ApplicationDbContext platform,
    ICurrentUserService currentUser,
    IMembershipService memberships,
    IAuditLog audit,
    INotifier notifier) : IRefundService
{
    public async Task<IReadOnlyList<AdminPaymentDto>> ListAsync(string? status, string? search, CancellationToken cancellationToken)
    {
        var query = platform.Payments.AsNoTracking().Where(p => p.Status != PaymentStatus.Pending);
        if (Enum.TryParse<PaymentStatus>(status, true, out var parsed))
            query = query.Where(p => p.Status == parsed);

        var rows = from p in query
                   join o in platform.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
                   join u in platform.Users.AsNoTracking() on p.UserId equals u.Id
                   select new { p, OrgName = o.Name, OrgSlug = o.Slug, u.FullName, u.UserName };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            rows = rows.Where(r => r.p.CourseTitle.ToLower().Contains(term) || r.OrgName.ToLower().Contains(term)
                                   || r.OrgSlug.ToLower().Contains(term) || (r.UserName ?? "").ToLower().Contains(term) || r.FullName.ToLower().Contains(term));
        }
        var page = await rows.OrderByDescending(r => r.p.CreatedAtUtc).Take(100).ToListAsync(cancellationToken);

        var payerIds = page.Where(r => r.p.PaidByUserId != null).Select(r => r.p.PaidByUserId!.Value).Distinct().ToList();
        var payers = await platform.Users.AsNoTracking().Where(u => payerIds.Contains(u.Id))
            .Select(u => new { u.Id, Name = u.FullName == "" ? u.UserName : u.FullName }).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);

        return page.Select(r => ToDto(r.p, r.OrgName, r.OrgSlug, Name(r.FullName, r.UserName),
            r.p.PaidByUserId is { } payer && payers.TryGetValue(payer, out var n) ? n : null)).ToList();
    }

    public async Task<Result<AdminPaymentDto>> RefundAsync(Guid paymentId, string reason, CancellationToken cancellationToken)
    {
        var payment = await platform.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId, cancellationToken);
        if (payment is null)
            return Result<AdminPaymentDto>.NotFound("Payment not found.");
        if (payment.Status == PaymentStatus.Refunded)
            return Result<AdminPaymentDto>.Conflict("This payment was already refunded.");
        if (payment.Status != PaymentStatus.Succeeded)
            return Result<AdminPaymentDto>.Conflict("Only a completed payment can be refunded.");

        var now = DateTime.UtcNow;
        await using (var transaction = await platform.Database.BeginTransactionAsync(cancellationToken))
        {
            // The status change is conditional, so two refunds at once settle exactly one way.
            var changed = await platform.Payments.Where(p => p.Id == paymentId && p.Status == PaymentStatus.Succeeded)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Status, PaymentStatus.Refunded)
                    .SetProperty(p => p.RefundedAtUtc, now)
                    .SetProperty(p => p.RefundedByUserId, currentUser.UserId)
                    .SetProperty(p => p.RefundReason, reason), cancellationToken);
            if (changed == 0)
                return Result<AdminPaymentDto>.Conflict("This payment was already refunded.");

            var sale = await platform.LedgerEntries.AsNoTracking().Where(l => l.PaymentId == paymentId && !l.IsReversal).ToListAsync(cancellationToken);
            var transactionId = Guid.NewGuid();
            platform.LedgerEntries.AddRange(sale.Select(l => new LedgerEntry
            {
                TransactionId = transactionId,
                Account = l.Account,
                OrganizationId = l.OrganizationId,
                Amount = -l.Amount,
                Currency = l.Currency,
                PaymentId = paymentId,
                IsReversal = true,
                Description = $"Refund: {payment.CourseTitle}"
            }));

            // Take back the access this purchase gave (a seat from another source, such as a class roster, stays).
            await platform.Enrollments.Where(e => e.UserId == payment.UserId && e.CourseId == payment.CourseId
                                                  && e.Source == EnrollmentSource.Purchase && e.Status == EnrollmentStatus.Active)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, EnrollmentStatus.Revoked), cancellationToken);

            await platform.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        memberships.Invalidate(payment.UserId, payment.OrganizationId);

        await audit.WriteAsync("payment.refund", currentUser.UserId, payment.UserId, payment.OrganizationId,
            $"Refunded payment {payment.Id}: {payment.Amount:0.00} {payment.Currency} for {payment.CourseTitle}. Reason: {reason}", cancellationToken);

        var recipients = new[] { payment.UserId, payment.PaidByUserId ?? payment.UserId }.Distinct().ToList();
        await notifier.NotifyAsync(new OutgoingNotification(recipients, payment.OrganizationId, NotificationType.Refund, "Your payment was refunded",
            $"{payment.Amount:0.00} {payment.Currency} for \"{payment.CourseTitle}\" is being returned to you, and access to the course ended.",
            "/search", SendEmail: true), cancellationToken);

        var org = await platform.Organizations.AsNoTracking().FirstAsync(o => o.Id == payment.OrganizationId, cancellationToken);
        var student = await platform.Users.AsNoTracking().FirstAsync(u => u.Id == payment.UserId, cancellationToken);
        var refunded = await platform.Payments.AsNoTracking().FirstAsync(p => p.Id == paymentId, cancellationToken);
        return Result<AdminPaymentDto>.Success(ToDto(refunded, org.Name, org.Slug, Name(student.FullName, student.UserName), null));
    }

    private static string Name(string? fullName, string? userName) => string.IsNullOrWhiteSpace(fullName) ? userName ?? string.Empty : fullName;

    private static AdminPaymentDto ToDto(Payment p, string orgName, string orgSlug, string student, string? paidBy) =>
        new(p.Id, p.Status.ToString(), p.CourseTitle, p.Amount, p.Currency, p.OrganizationId, orgName, orgSlug, student, paidBy,
            p.CreatedAtUtc, p.CompletedAtUtc, p.RefundedAtUtc, p.RefundReason);
}
