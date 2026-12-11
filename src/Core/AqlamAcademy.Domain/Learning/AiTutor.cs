using AqlamAcademy.Domain.Common;

namespace AqlamAcademy.Domain.Learning;

/// <summary>A teacher's switches for the course's AI tutor (Al-Musa'id). Off by default; one row per course.</summary>
public class CourseAiSettings : BaseEntity
{
    public const int DefaultDailyLimit = 20;
    public const int MaxDailyLimit = 500;
    public const int MaxCustomPromptLength = 1000;
    public const int MaxWelcomeLength = 250;

    public Guid CourseId { get; set; }
    public bool IsEnabled { get; set; }
    /// <summary>Questions one student may ask per day in this course; 0 closes the tutor to students.</summary>
    public int DailyQueryLimit { get; set; } = DefaultDailyLimit;
    /// <summary>Extra guidance from the teacher (tone, level). Never replaces the safety rules.</summary>
    public string? CustomPrompt { get; set; }
    /// <summary>Null = the default greeting.</summary>
    public string? WelcomeMessage { get; set; }
}

/// <summary>One question to the tutor and what came back; kept for the daily limit, quality feedback and cost tracking.</summary>
public class AiQuery : BaseEntity
{
    public Guid CourseId { get; set; }
    public Guid? LessonId { get; set; }
    public Guid UserId { get; set; }

    public string Question { get; set; } = string.Empty;
    public string Answer { get; set; } = string.Empty;
    /// <summary>True when the materials did not cover the question and the tutor said so instead of guessing.</summary>
    public bool Refused { get; set; }
    /// <summary>Lessons the answer was drawn from, as JSON (lesson id, title).</summary>
    public string SourcesJson { get; set; } = "[]";

    /// <summary>"local" (built-in, no outside service) or the model that answered.</summary>
    public string Provider { get; set; } = "local";
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }

    /// <summary>1 = helpful, -1 = not helpful, null = not rated.</summary>
    public int? Rating { get; set; }
}
