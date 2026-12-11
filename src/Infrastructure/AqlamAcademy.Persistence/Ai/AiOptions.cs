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
    public int MaxAnswerTokens { get; set; } = 700;
    /// <summary>Share of the question's meaningful words the materials must contain before the tutor answers at all.</summary>
    public double MinCoverage { get; set; } = 0.5;

    public bool UsesAnthropic => string.Equals(Provider, AnthropicProvider, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(ApiKey);
}
