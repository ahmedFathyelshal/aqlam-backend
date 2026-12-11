using System.Text.Json;
using System.Text.RegularExpressions;
using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Application.Common.Models;
using AqlamAcademy.Application.Features.Learning;
using AqlamAcademy.Domain.Learning;
using AqlamAcademy.Infrastructure.Persistence.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Services;

/// <summary>
/// Al-Musa'id. Rules, in order: the teacher must have switched it on for the course; the student must be enrolled
/// (or be staff previewing); the daily limit applies; only lessons the student can open are read; if the materials do
/// not cover the question the tutor says so instead of guessing, and no model is called at all.
/// </summary>
public partial class AiTutorService(
    TenantDbContext tenant,
    LearnerAccess access,
    ICurrentUserService currentUser,
    ICurrentOrganization currentOrganization,
    IAuditLog audit,
    IOptions<AiOptions> options,
    LocalTutorModel local,
    AnthropicTutorModel anthropic) : IAiTutorService
{
    private const int MinQuestionLength = 5;
    private const int MaxQuestionLength = 500;

    public async Task<Result<AiSettingsDto>> GetSettingsAsync(Guid courseId, CancellationToken cancellationToken)
    {
        var course = await tenant.Courses.AsNoTracking().Include(c => c.Chapters).ThenInclude(ch => ch.Lessons).ThenInclude(l => l.Resources)
            .AsSplitQuery().FirstOrDefaultAsync(c => c.Id == courseId, cancellationToken);
        if (course is null)
            return Result<AiSettingsDto>.NotFound("Course not found.");
        return Result<AiSettingsDto>.Success(await ToDtoAsync(course, cancellationToken));
    }

    public async Task<Result<AiSettingsDto>> SaveSettingsAsync(Guid courseId, SaveAiSettingsRequest request, CancellationToken cancellationToken)
    {
        if (request.DailyQueryLimit is < 0 or > CourseAiSettings.MaxDailyLimit)
            return Result<AiSettingsDto>.Failure([$"The daily limit must be between 0 and {CourseAiSettings.MaxDailyLimit}."]);
        var prompt = Clean(request.CustomPrompt);
        var welcome = Clean(request.WelcomeMessage);
        if (prompt?.Length > CourseAiSettings.MaxCustomPromptLength)
            return Result<AiSettingsDto>.Failure([$"The extra guidance is limited to {CourseAiSettings.MaxCustomPromptLength} characters."]);
        if (welcome?.Length > CourseAiSettings.MaxWelcomeLength)
            return Result<AiSettingsDto>.Failure([$"The welcome message is limited to {CourseAiSettings.MaxWelcomeLength} characters."]);

        var course = await tenant.Courses.AsNoTracking().Include(c => c.Chapters).ThenInclude(ch => ch.Lessons).ThenInclude(l => l.Resources)
            .AsSplitQuery().FirstOrDefaultAsync(c => c.Id == courseId, cancellationToken);
        if (course is null)
            return Result<AiSettingsDto>.NotFound("Course not found.");

        var settings = await tenant.CourseAiSettings.FirstOrDefaultAsync(s => s.CourseId == courseId, cancellationToken);
        var changedSwitch = settings?.IsEnabled != request.IsEnabled;
        if (settings is null)
            tenant.CourseAiSettings.Add(settings = new CourseAiSettings { CourseId = courseId });
        settings.IsEnabled = request.IsEnabled;
        settings.DailyQueryLimit = request.DailyQueryLimit;
        settings.CustomPrompt = prompt;
        settings.WelcomeMessage = welcome;
        await tenant.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(changedSwitch ? "course.ai.toggle" : "course.ai.settings", currentUser.UserId, null, currentOrganization.OrganizationId,
            $"course={courseId} enabled={request.IsEnabled} dailyLimit={request.DailyQueryLimit}", cancellationToken);
        return Result<AiSettingsDto>.Success(await ToDtoAsync(course, cancellationToken));
    }

    public async Task<Result<AiStatusDto>> GetStatusAsync(Guid courseId, CancellationToken cancellationToken)
    {
        var resolved = await ResolveAsync(courseId, cancellationToken);
        if (resolved.Failure is { } failure)
            return Result<AiStatusDto>.Failure(failure.ErrorType, failure.Errors.ToArray());

        var settings = resolved.Settings;
        var ready = resolved.Passages.Count > 0;
        if (settings is not { IsEnabled: true } || settings.DailyQueryLimit == 0 || !ready)
            return Result<AiStatusDto>.Success(new AiStatusDto(false, null, 0, 0));
        return Result<AiStatusDto>.Success(new AiStatusDto(true, settings.WelcomeMessage, EffectiveLimit(settings), await RemainingAsync(courseId, settings, resolved.IsPreview, cancellationToken)));
    }

    public async Task<Result<AiAnswerDto>> AskAsync(Guid courseId, AskTutorRequest request, CancellationToken cancellationToken)
    {
        var question = Clean(request.Question) ?? string.Empty;
        if (question.Length < MinQuestionLength || question.Length > MaxQuestionLength)
            return Result<AiAnswerDto>.Failure([$"The question must be between {MinQuestionLength} and {MaxQuestionLength} characters."]);

        var resolved = await ResolveAsync(courseId, cancellationToken);
        if (resolved.Failure is { } failure)
            return Result<AiAnswerDto>.Failure(failure.ErrorType, failure.Errors.ToArray());
        var settings = resolved.Settings;
        if (settings is not { IsEnabled: true })
            return Result<AiAnswerDto>.Failure(ResultErrorType.Forbidden, "The study helper is not turned on for this course.");

        var remaining = await RemainingAsync(courseId, settings, resolved.IsPreview, cancellationToken);
        if (remaining <= 0)
            return Result<AiAnswerDto>.Failure(ResultErrorType.TooManyRequests, "You have used today's questions. See you tomorrow!");

        var found = KnowledgeBase.Retrieve(resolved.Passages, question, request.LessonId, Math.Max(1, options.Value.PassagesPerQuestion));
        var query = new AiQuery { CourseId = courseId, LessonId = request.LessonId, UserId = currentUser.UserId, Question = question };

        if (found.Passages.Count == 0 || found.Coverage < options.Value.MinCoverage)
        {
            query.Refused = true;
        }
        else
        {
            var reply = options.Value.UsesAnthropic
                ? await anthropic.AnswerAsync(question, found, settings.CustomPrompt, Language(question), cancellationToken)
                : null;
            if (reply is not null && reply.Answer.Trim() == AnthropicTutorModel.NotCovered)
            {
                query.Refused = true;
                (query.Provider, query.InputTokens, query.OutputTokens) = (reply.Provider, reply.InputTokens, reply.OutputTokens);
            }
            else
            {
                reply ??= local.Answer(found, options.Value.MaxAnswerChars);
                (query.Answer, query.Provider, query.InputTokens, query.OutputTokens) = (Truncate(reply.Answer, 5800), reply.Provider, reply.InputTokens, reply.OutputTokens);
            }
        }

        var sources = query.Refused ? [] : found.Passages.GroupBy(p => p.LessonId).Take(3)
            .Select(g => new AiSourceDto(g.Key, g.First().LessonTitle, Truncate(g.First().Text, options.Value.MaxSourceChars))).ToList();
        query.SourcesJson = JsonSerializer.Serialize(sources.Select(s => new { s.LessonId, s.LessonTitle }));
        tenant.AiQueries.Add(query);
        await tenant.SaveChangesAsync(cancellationToken);

        return Result<AiAnswerDto>.Success(new AiAnswerDto(query.Id, query.Answer, query.Refused, sources, Math.Max(0, remaining - 1)));
    }

    public async Task<Result> RateAsync(Guid courseId, Guid queryId, bool helpful, CancellationToken cancellationToken)
    {
        var query = await tenant.AiQueries.FirstOrDefaultAsync(q => q.Id == queryId && q.CourseId == courseId && q.UserId == currentUser.UserId, cancellationToken);
        if (query is null)
            return Result<bool>.NotFound("Answer not found.");
        query.Rating = helpful ? 1 : -1;
        await tenant.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private sealed record Resolved(Result? Failure, CourseAiSettings? Settings, List<Passage> Passages, bool IsPreview);

    /// <summary>Access check plus the passages this student may read right now (open lessons only).</summary>
    private async Task<Resolved> ResolveAsync(Guid courseId, CancellationToken cancellationToken)
    {
        var resolved = await access.ResolveAsync(courseId, cancellationToken);
        if (resolved.Failure is not null)
            return new Resolved(resolved.Failure, null, [], false);

        var course = resolved.Course!;
        var settings = await tenant.CourseAiSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CourseId == courseId, cancellationToken);
        if (settings is not { IsEnabled: true })
            return new Resolved(null, settings, [], resolved.IsPreview);

        var progress = await access.LoadProgressAsync(courseId, cancellationToken);
        var locks = access.EvaluateLocks(course, resolved.Enrollment, resolved.IsPreview, progress);
        var passages = KnowledgeBase.Build(course, lesson => locks.TryGetValue(lesson.Id, out var state) && !state.IsLocked);
        return new Resolved(null, settings, passages, resolved.IsPreview);
    }

    private async Task<int> RemainingAsync(Guid courseId, CourseAiSettings settings, bool isPreview, CancellationToken cancellationToken)
    {
        if (isPreview)
            return EffectiveLimit(settings);
        var dayStart = DateTime.UtcNow.Date;
        var used = await tenant.AiQueries.CountAsync(q => q.CourseId == courseId && q.UserId == currentUser.UserId && q.CreatedAtUtc >= dayStart, cancellationToken);
        return Math.Max(0, EffectiveLimit(settings) - used);
    }

    /// <summary>The teacher's daily limit, never above the platform ceiling.</summary>
    private int EffectiveLimit(CourseAiSettings settings) => Math.Min(settings.DailyQueryLimit, Math.Max(1, options.Value.MaxQuestionsPerDay));

    private async Task<AiSettingsDto> ToDtoAsync(Domain.Courses.Course course, CancellationToken cancellationToken)
    {
        var settings = await tenant.CourseAiSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CourseId == course.Id, cancellationToken);
        var lessons = KnowledgeBase.Build(course, _ => true).Select(p => p.LessonId).Distinct().Count();
        return new AiSettingsDto(settings?.IsEnabled ?? false, settings?.DailyQueryLimit ?? CourseAiSettings.DefaultDailyLimit,
            settings?.CustomPrompt, settings?.WelcomeMessage, lessons > 0, lessons, options.Value.UsesAnthropic ? options.Value.Model : LocalTutorModel.Name);
    }

    /// <summary>Plain text only: tags and control characters removed, spaces collapsed. Null when nothing is left.</summary>
    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var clean = Regex.Replace(KnowledgeBase.Plain(text), @"\p{C}", " ").Trim();
        return clean.Length == 0 ? null : clean;
    }

    private static string Language(string text) => text.Any(c => c is >= '\u0600' and <= '\u06FF') ? "ar" : "en";

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + "…";
}
