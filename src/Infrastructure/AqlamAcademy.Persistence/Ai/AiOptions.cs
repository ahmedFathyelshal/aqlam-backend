namespace AqlamAcademy.Infrastructure.Persistence.Ai;

/// <summary>
/// Settings of the AI tutor. With no key the tutor still works: it answers from the teacher's lesson text without any
/// outside service ("Local"). Set Provider to Anthropic and give a key to have Claude word the answers.
/// </summary>
public class AiOptions
{
    public const string SectionName = "AiTutor";
    public const string AnthropicProvider = "Anthropic";

    public string Provider { get; set; } = "Local";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "claude-haiku-5-5";
    public string BaseUrl { get; set; } = "https://api.anthropic.com";
    public int TimeoutSeconds { get; set; } = 10;
    /// <summary>Longest answer Claude may write. Short on purpose: a tutor answers a question, it does not reproduce a lesson.</summary>
    public int MaxAnswerTokens { get; set; } = 250;
    /// <summary>Longest answer of the built-in tutor, in characters, however many passages match.</summary>
    public int MaxAnswerChars { get; set; } = 500;
    /// <summary>How much of a lesson is shown as the "source" under an answer.</summary>
    public int MaxSourceChars { get; set; } = 100;
    /// <summary>How many matching passages are used for one answer (and sent to Claude).</summary>
    public int PassagesPerQuestion { get; set; } = 3;
    /// <summary>Platform ceiling on questions one student may ask per course per day, whatever the teacher sets.</summary>
    public int MaxQuestionsPerDay { get; set; } = 30;
    /// <summary>Share of the question's meaningful words the materials must contain before the tutor answers at all.</summary>
    public double MinCoverage { get; set; } = 0.5;

    public bool UsesAnthropic => string.Equals(Provider, AnthropicProvider, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(ApiKey);
}
