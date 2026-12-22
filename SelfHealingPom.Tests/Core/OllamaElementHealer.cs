using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SelfHealingPom.Configuration;

namespace SelfHealingPom.Core;

/// <summary>Asks a local Ollama model for replacement locators. Stateless: one request = one fresh context.</summary>
public sealed class OllamaElementHealer : IElementHealer
{
    private const string SystemPrompt =
        "You repair broken web UI locators for an automated browser test framework.\n" +
        "You receive the intent and test role of ONE element, its stale locators, locators that already failed, and a pruned live DOM.\n" +
        "Respond with a single JSON object and nothing else (no prose, no markdown fences):\n" +
        "{\"id\": string|null, \"css\": string|null, \"xpath\": string|null, \"text\": string|null, \"reasoning\": string}\n" +
        "\n" +
        "Rules:\n" +
        "- Inspect the DOM as a hierarchy: use the candidate element's tag, attributes, visible text, parent, and ancestor/sibling context.\n" +
        "- Build id, css, and xpath locators from the matching DOM element and its actual ancestry; do not guess unrelated paths.\n" +
        "- Match the element's role in the test using PAGE, ELEMENT, and INTENT. Do not select an element based on matching text alone when its parent/context indicates a different role.\n" +
        "- Preference order is id, then css, then xpath, then text. Provide every field you can support; use null for the rest.\n" +
        "- \"id\" is the raw value of the element's id attribute, NOT a selector.\n" +
        "- \"text\" is the exact visible text of the intended element, not a text selector or a description.\n" +
        "- Each locator must match EXACTLY ONE element in the DOM you were given and identify the intended element, not merely a similar element.\n" +
        "- Prefer stable hooks (id, data-test, data-testid, name, aria-label) over generated or utility class names; use exact text only when it is a reliable unique identifier.\n" +
        "- Avoid positional selectors (nth-child, [3]) unless there is no alternative.\n" +
        "- css may use Playwright extensions such as :has-text() and :text-is(). xpath must start with //.\n" +
        "- NEVER repeat a locator listed under FAILED.\n" +
        "- If no candidate can be confidently matched to the intended element, return all locator fields null and explain why in \"reasoning\".";

    private static readonly JsonSerializerOptions ParseOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _http;
    private readonly Func<HealingOptions> _options;
    private readonly ILogger _logger;

    public OllamaElementHealer(HttpClient http, Func<HealingOptions> options, ILogger logger)
    {
        _http = http;
        _options = options;
        _logger = logger;
    }

    public async Task<HealingSuggestion?> SuggestAsync(HealingRequest request, CancellationToken ct)
    {
        var opts = _options();
        var body = new
        {
            model = opts.Model,
            stream = false,
            format = "json",
            messages = new[]
            {
                new { role = "system", content = SystemPrompt },
                new { role = "user", content = BuildPrompt(request) }
            }
        };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(opts.RequestTimeoutSeconds));

        using var response = await _http.PostAsJsonAsync(opts.Endpoint, body, cts.Token).ConfigureAwait(false);
        var payload = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Ollama returned {Status}: {Body}", (int)response.StatusCode, Truncate(payload, 500));
            return null;
        }

        using var doc = JsonDocument.Parse(payload);
        var text = doc.RootElement.GetProperty("message").GetProperty("content").GetString();
        return ParseSuggestion(text ?? "");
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

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
