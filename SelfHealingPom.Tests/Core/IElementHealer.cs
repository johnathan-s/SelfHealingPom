namespace SelfHealingPom.Core;

/// <summary>One self-contained healing request. Every attempt gets a fresh one, so context never accumulates.</summary>
public sealed record HealingRequest(
    string PageName,
    string ElementName,
    ElementDefinition Current,
    IReadOnlyList<string> FailedSelectors,
    string PageUrl,
    string DomSnapshot,
    int Attempt,
    int MaxAttempts);

/// <summary>Replacement locators proposed by the healer. Null/blank fields mean "no suggestion for that strategy".</summary>
public sealed record HealingSuggestion(
    string? Id,
    string? Css,
    string? XPath,
    string? Reasoning = null,
    string? Text = null);

/// <summary>Thrown when the healer can't work at all (for example, when the local Ollama server is unavailable).</summary>
public sealed class HealerUnavailableException : Exception
{
    public HealerUnavailableException(string message) : base(message) { }
}

public interface IElementHealer
{
    Task<HealingSuggestion?> SuggestAsync(HealingRequest request, CancellationToken ct);
}
