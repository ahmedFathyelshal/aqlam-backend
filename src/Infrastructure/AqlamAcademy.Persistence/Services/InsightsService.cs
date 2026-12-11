using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Teacher.Insights;
using AqlamAcademy.Domain.Learning;
using AqlamAcademy.Domain.Payments;
using Microsoft.EntityFrameworkCore;

namespace AqlamAcademy.Infrastructure.Persistence.Services;

/// <summary>
/// Teacher insights (epic 5): who is learning, who needs a call, where students stop, what was earned.
/// Everything is scoped to the current organization (enrollments by organization id, course data by the tenant store).
/// </summary>
public class InsightsService(ApplicationDbContext platform, TenantDbContext tenant, ICurrentOrganization currentOrganization) : IInsightsService
{
    private const int DefaultThreshold = 50;
    private const int InactiveDays = 14;
    private const int RiskListShown = 50;

    public async Task<Result<TeacherInsightsDto>> GetAsync(int? threshold, CancellationToken cancellationToken)
    {
        if (currentOrganization.OrganizationId is not { } orgId)
            return Result<TeacherInsightsDto>.NotFound("Organization not found.");

        var limit = Math.Clamp(threshold ?? DefaultThreshold, 1, 100);
        var now = DateTime.UtcNow;
        var weekAgo = now.AddDays(-7);

        var courses = await tenant.Courses.AsNoTracking().Select(c => new { c.Id, c.Title }).ToListAsync(cancellationToken);
        var courseTitles = courses.ToDictionary(c => c.Id, c => c.Title);

        var enrollments = await platform.Enrollments.AsNoTracking()
            .Where(e => e.OrganizationId == orgId && e.Status == EnrollmentStatus.Active)
            .Select(e => new { e.UserId, e.CourseId, e.ProgressPercent, e.LastAccessedAtUtc, e.StartsAtUtc })
            .ToListAsync(cancellationToken);
        enrollments = enrollments.Where(e => courseTitles.ContainsKey(e.CourseId)).ToList();

        var attempts = await tenant.QuizAttempts.AsNoTracking()
            .Where(a => a.SubmittedAtUtc != null)
            .Select(a => new { a.UserId, a.QuizId, a.CourseId, a.LessonId, a.Percent, a.SubmittedAtUtc })
            .ToListAsync(cancellationToken);
        var lessonTitles = await QuizTitlesAsync(attempts.Select(a => a.LessonId).Distinct().ToList(), cancellationToken);

        // The latest submitted attempt per student and quiz is the result that counts.
        var latest = attempts.GroupBy(a => (a.UserId, a.QuizId)).Select(g => g.OrderByDescending(a => a.SubmittedAtUtc).First()).ToList();

        var totals = new InsightTotalsDto(
            enrollments.Select(e => e.UserId).Distinct().Count(),
            enrollments.Where(e => e.LastAccessedAtUtc >= weekAgo).Select(e => e.UserId).Distinct().Count(),
            enrollments.Count == 0 ? 0 : (int)Math.Round(enrollments.Average(e => e.ProgressPercent)),
            enrollments.Count(e => e.ProgressPercent >= 100));

        var courseRows = courses.Select(c =>
        {
            var rows = enrollments.Where(e => e.CourseId == c.Id).ToList();
            var results = latest.Where(a => a.CourseId == c.Id).ToList();
            return new CourseInsightDto(c.Id, c.Title, rows.Count, rows.Count(e => e.LastAccessedAtUtc >= weekAgo),
                rows.Count == 0 ? 0 : (int)Math.Round(rows.Average(e => e.ProgressPercent)), rows.Count(e => e.ProgressPercent >= 100),
                results.Count == 0 ? null : (int)Math.Round(results.Average(a => a.Percent)));
        }).Where(c => c.Learners > 0).OrderByDescending(c => c.Learners).ToList();

        // Risk list: low quiz result first (lowest score first), then students who have gone quiet.
        var risks = new List<(int Order, decimal Sort, AtRiskStudentDto Row)>();
        var progressOf = enrollments.ToDictionary(e => (e.UserId, e.CourseId), e => e);
        foreach (var a in latest.Where(a => a.Percent < limit && progressOf.ContainsKey((a.UserId, a.CourseId))))
        {
            var e = progressOf[(a.UserId, a.CourseId)];
            risks.Add((0, a.Percent, new AtRiskStudentDto(a.UserId, string.Empty, a.CourseId, courseTitles[a.CourseId], "LowQuiz",
                (int)Math.Round(a.Percent), lessonTitles.GetValueOrDefault(a.LessonId), e.LastAccessedAtUtc, e.ProgressPercent)));
        }
        var flagged = risks.Select(r => (r.Row.UserId, r.Row.CourseId)).ToHashSet();
        var quietSince = now.AddDays(-InactiveDays);
        foreach (var e in enrollments.Where(e => e.ProgressPercent < 100 && (e.LastAccessedAtUtc ?? e.StartsAtUtc) < quietSince && e.StartsAtUtc < quietSince && !flagged.Contains((e.UserId, e.CourseId))))
            risks.Add((1, e.LastAccessedAtUtc?.Ticks ?? 0, new AtRiskStudentDto(e.UserId, string.Empty, e.CourseId, courseTitles[e.CourseId], "Inactive",
                null, null, e.LastAccessedAtUtc, e.ProgressPercent)));

        var ordered = risks.OrderBy(r => r.Order).ThenBy(r => r.Sort).ToList();
        var shown = ordered.Take(RiskListShown).Select(r => r.Row).ToList();
        var names = await NamesAsync(shown.Select(r => r.UserId).Distinct().ToList(), cancellationToken);
        shown = shown.Select(r => r with { FullName = names.GetValueOrDefault(r.UserId, string.Empty) }).ToList();

        return Result<TeacherInsightsDto>.Success(new TeacherInsightsDto(totals, courseRows, limit, ordered.Count, shown));
    }

    public async Task<Result<CourseInsightDetailDto>> GetCourseAsync(Guid courseId, CancellationToken cancellationToken)
    {
        if (currentOrganization.OrganizationId is not { } orgId)
            return Result<CourseInsightDetailDto>.NotFound("Organization not found.");

        var course = await tenant.Courses.AsNoTracking().Include(c => c.Chapters).ThenInclude(ch => ch.Lessons)
            .FirstOrDefaultAsync(c => c.Id == courseId, cancellationToken);
        if (course is null)
            return Result<CourseInsightDetailDto>.NotFound("Course not found.");

        var learners = await platform.Enrollments.AsNoTracking()
            .CountAsync(e => e.OrganizationId == orgId && e.CourseId == courseId && e.Status == EnrollmentStatus.Active, cancellationToken);

        var progress = await tenant.LessonProgress.AsNoTracking().Where(p => p.CourseId == courseId)
            .Select(p => new { p.LessonId, p.WatchedPercent, Done = p.CompletedAtUtc != null }).ToListAsync(cancellationToken);
        var byLesson = progress.GroupBy(p => p.LessonId).ToDictionary(g => g.Key, g => g.ToList());

        var lessons = LessonAccess.VisibleLessons(course).Select(l =>
        {
            var rows = byLesson.GetValueOrDefault(l.Id) ?? [];
            var done = rows.Count(r => r.Done);
            return new LessonInsightDto(l.Id, l.Title, l.Type.ToString(), rows.Count, done,
                learners == 0 ? 0 : Math.Min(100, (int)Math.Round(done * 100.0 / learners)),
                rows.Count == 0 ? 0 : (int)Math.Round(rows.Average(r => r.WatchedPercent)));
        }).ToList();

        var quizzes = await tenant.Quizzes.AsNoTracking().Where(q => q.CourseId == courseId).Select(q => new { q.Id, q.LessonId, q.PassPercent }).ToListAsync(cancellationToken);
        var attempts = await tenant.QuizAttempts.AsNoTracking().Where(a => a.CourseId == courseId && a.SubmittedAtUtc != null)
            .Select(a => new { a.QuizId, a.UserId, a.Percent, a.Passed, a.SubmittedAtUtc }).ToListAsync(cancellationToken);
        var titles = course.Chapters.SelectMany(c => c.Lessons).ToDictionary(l => l.Id, l => l.Title);

        var quizRows = quizzes.Select(q =>
        {
            var all = attempts.Where(a => a.QuizId == q.Id).ToList();
            var latest = all.GroupBy(a => a.UserId).Select(g => g.OrderByDescending(a => a.SubmittedAtUtc).First()).ToList();
            return new QuizInsightDto(q.LessonId, titles.GetValueOrDefault(q.LessonId, string.Empty), all.Count, latest.Count,
                latest.Count == 0 ? 0 : (int)Math.Round(latest.Average(a => a.Percent)),
                latest.Count == 0 ? 0 : (int)Math.Round(latest.Count(a => a.Passed) * 100.0 / latest.Count), q.PassPercent);
        }).Where(q => q.Attempts > 0).ToList();

        return Result<CourseInsightDetailDto>.Success(new CourseInsightDetailDto(course.Id, course.Title, learners, lessons, quizRows));
    }

    public async Task<Result<RevenueInsightsDto>> GetRevenueAsync(CancellationToken cancellationToken)
    {
        if (currentOrganization.OrganizationId is not { } orgId)
            return Result<RevenueInsightsDto>.NotFound("Organization not found.");

        var now = DateTime.UtcNow;
        var from = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-11);

        var payments = await platform.Payments.AsNoTracking()
            .Where(p => p.OrganizationId == orgId && (p.Status == PaymentStatus.Succeeded || p.Status == PaymentStatus.Refunded) && p.CompletedAtUtc >= from)
            .Select(p => new { p.Id, p.CourseId, p.CourseTitle, p.Amount, p.Currency, p.Status, p.CompletedAtUtc })
            .ToListAsync(cancellationToken);
        var ids = payments.Select(p => p.Id).ToList();
        var net = (await platform.LedgerEntries.AsNoTracking()
                .Where(l => l.Account == LedgerAccount.OrganizationEarnings && l.PaymentId != null && ids.Contains(l.PaymentId.Value))
                .Select(l => new { PaymentId = l.PaymentId!.Value, l.Amount }).ToListAsync(cancellationToken))
            .GroupBy(l => l.PaymentId).ToDictionary(g => g.Key, g => -g.Sum(l => l.Amount));

        var months = payments.GroupBy(p => (Month: p.CompletedAtUtc!.Value.ToString("yyyy-MM"), p.Currency))
            .Select(g => new RevenueMonthDto(g.Key.Month, g.Key.Currency,
                g.Count(p => p.Status == PaymentStatus.Succeeded), g.Count(p => p.Status == PaymentStatus.Refunded),
                g.Where(p => p.Status == PaymentStatus.Succeeded).Sum(p => p.Amount), g.Sum(p => net.GetValueOrDefault(p.Id))))
            .OrderByDescending(m => m.Month).ThenBy(m => m.Currency).ToList();

        var courses = payments.Where(p => p.Status == PaymentStatus.Succeeded).GroupBy(p => (p.CourseId, p.Currency))
            .Select(g => new RevenueCourseDto(g.Key.CourseId, g.OrderByDescending(p => p.CompletedAtUtc).First().CourseTitle, g.Key.Currency,
                g.Count(), g.Sum(p => net.GetValueOrDefault(p.Id))))
            .OrderByDescending(c => c.Net).Take(10).ToList();

        return Result<RevenueInsightsDto>.Success(new RevenueInsightsDto(months, courses));
    }

    private async Task<Dictionary<Guid, string>> QuizTitlesAsync(List<Guid> lessonIds, CancellationToken cancellationToken) =>
        await tenant.CourseLessons.AsNoTracking().Where(l => lessonIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Title, cancellationToken);

    private async Task<Dictionary<Guid, string>> NamesAsync(List<Guid> userIds, CancellationToken cancellationToken) =>
        await platform.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, Name = u.FullName == "" ? u.UserName : u.FullName })
            .ToDictionaryAsync(u => u.Id, u => u.Name ?? string.Empty, cancellationToken);
}
