using AqlamAcademy.Application.Common.Models;

namespace AqlamAcademy.Application.Features.Learning;

/// <summary>What the teacher sees in the course's "AI" tab. Ready = the course has lesson text the tutor can read.</summary>
public record AiSettingsDto(bool IsEnabled, int DailyQueryLimit, string? CustomPrompt, string? WelcomeMessage, bool Ready, int MaterialLessons, string Provider);

public record SaveAiSettingsRequest(bool IsEnabled, int DailyQueryLimit, string? CustomPrompt, string? WelcomeMessage);

/// <summary>What the player needs to decide whether to show the tutor button and its greeting.</summary>
public record AiStatusDto(bool Available, string? WelcomeMessage, int DailyLimit, int RemainingToday);

public record AiSourceDto(Guid LessonId, string LessonTitle, string Excerpt);

public record AskTutorRequest(string Question, Guid? LessonId);

/// <summary>Refused = the materials do not cover the question (Answer is empty; the app shows its own wording).</summary>
public record AiAnswerDto(Guid QueryId, string Answer, bool Refused, IReadOnlyList<AiSourceDto> Sources, int RemainingToday);

public record RateAnswerRequest(bool Helpful);

/// <summary>Al-Musa'id: a tutor that answers only from the teacher's own lesson materials.</summary>
public interface IAiTutorService
{
    Task<Result<AiSettingsDto>> GetSettingsAsync(Guid courseId, CancellationToken cancellationToken);
    Task<Result<AiSettingsDto>> SaveSettingsAsync(Guid courseId, SaveAiSettingsRequest request, CancellationToken cancellationToken);

    Task<Result<AiStatusDto>> GetStatusAsync(Guid courseId, CancellationToken cancellationToken);
    Task<Result<AiAnswerDto>> AskAsync(Guid courseId, AskTutorRequest request, CancellationToken cancellationToken);
    Task<Result> RateAsync(Guid courseId, Guid queryId, bool helpful, CancellationToken cancellationToken);
}
