using AqlamAcademy.Application.Common.Models;

namespace AqlamAcademy.Application.Features.Teacher.Insights;

public record InsightTotalsDto(int Learners, int ActiveLast7Days, int AverageProgressPercent, int Completed);

public record CourseInsightDto(Guid CourseId, string Title, int Learners, int ActiveLast7Days, int AverageProgressPercent, int Completed, int? QuizAveragePercent);

/// <summary>A student worth reaching out to. Reason is "LowQuiz" or "Inactive".</summary>
public record AtRiskStudentDto(Guid UserId, string FullName, Guid CourseId, string CourseTitle, string Reason, int? QuizPercent, string? QuizTitle, DateTime? LastAccessedAtUtc, int ProgressPercent);

public record TeacherInsightsDto(
    InsightTotalsDto Totals,
    IReadOnlyList<CourseInsightDto> Courses,
    int AtRiskThresholdPercent,
    int AtRiskTotal,
    IReadOnlyList<AtRiskStudentDto> AtRisk);

/// <summary>Where students stop: per lesson, how many started and finished it.</summary>
public record LessonInsightDto(Guid LessonId, string Title, string Type, int Started, int Completed, int CompletionPercent, int AverageWatchedPercent);

public record QuizInsightDto(Guid LessonId, string Title, int Attempts, int Students, int AverageScorePercent, int PassRatePercent, int PassPercent);

public record CourseInsightDetailDto(Guid CourseId, string Title, int Learners, IReadOnlyList<LessonInsightDto> Lessons, IReadOnlyList<QuizInsightDto> Quizzes);

/// <summary>Money by month for the current organization: what was sold, given back, and what the organization kept.</summary>
public record RevenueMonthDto(string Month, string Currency, int Sales, int Refunds, decimal Gross, decimal Net);

public record RevenueInsightsDto(IReadOnlyList<RevenueMonthDto> Months, IReadOnlyList<RevenueCourseDto> Courses);

public record RevenueCourseDto(Guid CourseId, string Title, string Currency, int Sales, decimal Net);

public interface IInsightsService
{
    /// <param name="threshold">A quiz result below this percent puts a student on the risk list (default 50).</param>
    Task<Result<TeacherInsightsDto>> GetAsync(int? threshold, CancellationToken cancellationToken);

    Task<Result<CourseInsightDetailDto>> GetCourseAsync(Guid courseId, CancellationToken cancellationToken);

    /// <summary>Last twelve months, newest first. Finance permission is checked by the caller's route.</summary>
    Task<Result<RevenueInsightsDto>> GetRevenueAsync(CancellationToken cancellationToken);
}
