namespace SelfHealingPom.Configuration;

/// <summary>What to do when an element cannot be found even after self-healing is exhausted.</summary>
public enum NotFoundOutcome
{
    /// <summary>Throw <see cref="Core.ElementNotFoundException"/> (test fails).</summary>
    Fail,

    /// <summary>Throw <c>AssertInconclusiveException</c> (test is reported as Inconclusive).</summary>
    Inconclusive
}

public enum FailureScreenshotMode
{
    FullPage,
    HighlightElement
}

public sealed class FrameworkOptions
{
    public const string SectionName = "Framework";

    public string BaseUrl { get; set; } = "https://practicesoftwaretesting.com/";
    public string Browser { get; set; } = "chromium";
    public bool Headless { get; set; } = true;
    public float SlowMoMs { get; set; }
    public bool AutoInstallBrowsers { get; set; } = true;
    public int NavigationTimeoutMs { get; set; } = 30_000;

    public bool CaptureScreenshotOnError { get; set; } = true;
    public FailureScreenshotMode FailureScreenshotMode { get; set; } = FailureScreenshotMode.FullPage;

    /// <summary>How long a stored locator set is given to resolve to exactly one element before healing starts.</summary>
    public int ElementResolveTimeoutMs { get; set; } = 8_000;

    public NotFoundOutcome OnElementNotFound { get; set; } = NotFoundOutcome.Fail;

    /// <summary>Folder the Pages paths are relative to. Empty = the test output folder (AppContext.BaseDirectory).</summary>
    public string PomRootDirectory { get; set; } = "";

    /// <summary>One POM JSON file per page: page name -> path.</summary>
    public Dictionary<string, string> Pages { get; set; } = new();

    public HealingOptions Healing { get; set; } = new();
}

public sealed class HealingOptions
{
    public bool Enabled { get; set; } = true;
    public LlmProvider Provider { get; set; } = LlmProvider.Ollama;

    /// <summary>The "ralph loop" limit: number of independent, fresh-context AI attempts per broken element.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Time allowed for an AI-suggested locator to resolve to exactly one element.</summary>
    public int ValidationTimeoutMs { get; set; } = 1_500;

    /// <summary>Upper bound on the pruned DOM sent to the model, to keep each attempt's context small.</summary>
    public int MaxDomChars { get; set; } = 40_000;

    public string Model { get; set; } = "qwen3.8:latest";
    public string Endpoint { get; set; } = "http://localhost:11434/api/chat";
    public string ApiKeyEnvironmentVariable { get; set; } = "OPENAI_API_KEY";
    public int RequestTimeoutSeconds { get; set; } = 60;
    public string AgentPromptPath { get; set; } = ".github/agents/locator-healer.agent.md";
    public string SkillsPromptPath { get; set; } = ".github/skills/locator-healing/SKILL.md";
}

public enum LlmProvider
{
    Ollama,
    OpenAI
}
