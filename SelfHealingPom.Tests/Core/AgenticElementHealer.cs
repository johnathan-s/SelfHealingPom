using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using SelfHealingPom.Configuration;

namespace SelfHealingPom.Core;

/// <summary>Uses Microsoft Agent Framework to ask a configured LLM for replacement locators.</summary>
public sealed class AgenticElementHealer : IElementHealer
{
    private static readonly JsonSerializerOptions ParseOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly Func<HealingOptions> _options;
    private readonly ILogger _logger;
    private readonly IHealingAgentFactory _agentFactory;

    public AgenticElementHealer(HttpClient http, Func<HealingOptions> options, ILogger logger)
        : this(http, options, logger, new HealingAgentFactory(http))
    {
    }

    public AgenticElementHealer(
        HttpClient http,
        Func<HealingOptions> options,
        ILogger logger,
        IHealingAgentFactory agentFactory)
    {
        _options = options;
        _logger = logger;
        _agentFactory = agentFactory;
    }

    public async Task<HealingSuggestion?> SuggestAsync(HealingRequest request, CancellationToken ct)
    {
        var opts = _options();
        var agent = _agentFactory.Create(opts, HealingPromptFiles.Load(opts));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(opts.RequestTimeoutSeconds));

        var runOptions = new ChatClientAgentRunOptions
        {
            ChatOptions = new ChatOptions
            {
                ResponseFormat = ChatResponseFormat.ForJsonSchema<HealingSuggestion>(ParseOptions)
            }
        };

        try
        {
            var response = await agent.RunAsync(
                BuildPrompt(request),
                session: null,
                options: runOptions,
                cts.Token).ConfigureAwait(false);

            return ParseSuggestion(response.Text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "The configured healing provider request failed");
            return null;
        }
    }

    internal static HealingSuggestion? ParseSuggestion(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;

        try
        {
            return JsonSerializer.Deserialize<HealingSuggestion>(text[start..(end + 1)], ParseOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string BuildPrompt(HealingRequest r) => string.Join(Environment.NewLine, new[]
    {
        $"PAGE: {r.PageName}",
        $"URL: {r.PageUrl}",
        $"ELEMENT: {r.ElementName}",
        $"INTENT: {r.Current.Description}",
        $"ATTEMPT: {r.Attempt} of {r.MaxAttempts}",
        "",
        "STALE LOCATORS (no longer resolve to exactly one element):",
        $"id={r.Current.Id ?? "-"}  css={r.Current.Css ?? "-"}  xpath={r.Current.XPath ?? "-"}  text={r.Current.Text ?? "-"}",
        "",
        "FAILED (never repeat these):",
        string.Join(Environment.NewLine, r.FailedSelectors.Select(s => "- " + s)),
        "",
        "LIVE DOM (pruned HTML; nested tags show parent/ancestor relationships and text nodes show element text):",
        r.DomSnapshot
    });
}
