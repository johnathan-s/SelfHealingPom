using System.Text.Json;
using System.Text.Json.Serialization;

namespace SelfHealingPom.Core;

/// <summary>One locator strategy of an element, in Playwright selector syntax.</summary>
/// <param name="Strategy">"id", "css", "xpath" or "text".</param>
/// <param name="Raw">The value as stored in the JSON.</param>
/// <param name="Selector">The value ready to hand to <c>page.Locator()</c>.</param>
public readonly record struct SelectorRef(string Strategy, string Raw, string Selector);

/// <summary>An element of a page, as stored in the page's POM JSON file.</summary>
public sealed class ElementDefinition
{
    /// <summary>Human intent of the element. This is what the AI uses to find a replacement.</summary>
    [JsonPropertyName("description")] public string Description { get; set; } = "";

    /// <summary>Raw value of the id attribute (not a selector).</summary>
    [JsonPropertyName("id")] public string? Id { get; set; }

    [JsonPropertyName("css")] public string? Css { get; set; }

    [JsonPropertyName("xpath")] public string? XPath { get; set; }

    /// <summary>Exact visible text used as a Playwright text locator.</summary>
    [JsonPropertyName("text")] public string? Text { get; set; }

    [JsonPropertyName("healCount")] public int HealCount { get; set; }

    [JsonPropertyName("lastHealedUtc")] public DateTime? LastHealedUtc { get; set; }

    public ElementDefinition Clone() => (ElementDefinition)MemberwiseClone();

    /// <summary>Locator strategies in priority order: id, css, xpath, then exact text.</summary>
    public IReadOnlyList<SelectorRef> Selectors()
    {
        var list = new List<SelectorRef>(4);

        if (!string.IsNullOrWhiteSpace(Id))
        {
            var id = Id!.Replace("\\", "\\\\").Replace("\"", "\\\"");
            list.Add(new SelectorRef("id", Id!, $"css=[id=\"{id}\"]"));
        }

        if (!string.IsNullOrWhiteSpace(Css))
            list.Add(new SelectorRef("css", Css!, "css=" + Css));

        if (!string.IsNullOrWhiteSpace(XPath))
            list.Add(new SelectorRef("xpath", XPath!, "xpath=" + XPath));

        if (!string.IsNullOrWhiteSpace(Text))
            list.Add(new SelectorRef("text", Text!, "text=" + JsonSerializer.Serialize(Text)));

        return list;
    }

    public bool SameLocatorsAs(ElementDefinition other) =>
        Id == other.Id && Css == other.Css && XPath == other.XPath && Text == other.Text;
}

/// <summary>Shape of a POM JSON file (one file per page).</summary>
public sealed class PomFile
{
    [JsonPropertyName("page")] public string Page { get; set; } = "";
    [JsonPropertyName("url")] public string? Url { get; set; }

    [JsonPropertyName("elements")]
    public Dictionary<string, ElementDefinition> Elements { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>An immutable view of a POM file at a point in time. Pages hold one and ask the store if it is stale.</summary>
public sealed record PomSnapshot(string Path, long Version, DateTime LastWriteUtc, PomFile File)
{
    public ElementDefinition Get(string elementName) =>
        File.Elements.TryGetValue(elementName, out var def)
            ? def
            : throw new KeyNotFoundException(
                $"Element '{elementName}' is not defined in POM file '{Path}'. Defined: {string.Join(", ", File.Elements.Keys)}");
}

public sealed class ElementNotFoundException : Exception
{
    public ElementNotFoundException(string message) : base(message) { }
}
