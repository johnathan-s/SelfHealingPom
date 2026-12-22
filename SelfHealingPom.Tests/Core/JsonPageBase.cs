using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SelfHealingPom.Configuration;
using SelfHealingPom.Hooks;

namespace SelfHealingPom.Core;

/// <summary>
/// Base class for page objects whose element locators live in a JSON file instead of C# fields.
///
/// Flow for <see cref="ElementAsync"/>:
///   1. Refresh the local snapshot if the store says another test (or a human) changed the file.
///   2. Try id, css, xpath, then exact text (probed in parallel, honoured in priority order). Each must match exactly one element.
///   3. If none resolve: take the per-element heal lock, re-check (another test may have just healed it),
///      then run the "ralph loop": up to Healing.MaxAttempts independent AI calls, each with a fresh, small context
///      (element intent + failed locators + pruned DOM). The first suggestion that resolves is written to the JSON
///      file, a warning is logged, and the test continues.
///   4. If every attempt fails, throw ElementNotFoundException, or AssertInconclusiveException when configured.
/// </summary>
public abstract class JsonPageBase
{
    private readonly PomContext _ctx;
    private readonly string _pomPath;
    private PomSnapshot _snapshot = null!;

    protected JsonPageBase(IPage page, PomContext ctx, string pageName)
    {
        Page = page;
        _ctx = ctx;
        PageName = pageName;

        _pomPath = ctx.GetOptions().Pages.TryGetValue(pageName, out var path)
            ? path
            : throw new InvalidOperationException(
                $"No POM file is configured for page '{pageName}'. Add it under Framework:Pages in testsettings.json.");
    }

    protected IPage Page { get; }
    protected string PageName { get; }
    protected FrameworkOptions Options => _ctx.GetOptions();

    /// <summary>Async "constructor": loads the page's POM file once. Page classes expose this via a static CreateAsync.</summary>
    protected static async Task<T> InitializeAsync<T>(T page) where T : JsonPageBase
    {
        page._snapshot = await page._ctx.Store.GetAsync(page._pomPath).ConfigureAwait(false);
        return page;
    }

    // ---------------------------------------------------------------- element access helpers

    protected async Task ClickAsync(string elementName, CancellationToken ct = default) =>
        await (await ElementAsync(elementName, ct)).ClickAsync();

    protected async Task ExpectVisibleAsync(string elementName, CancellationToken ct = default) =>
        await Assertions.Expect(await ElementAsync(elementName, ct)).ToBeVisibleAsync();

    /// <summary>Resolves an element, healing its locators first if they are stale.</summary>
    protected async Task<ILocator> ElementAsync(string elementName, CancellationToken ct = default)
    {
        if (_ctx.Store.IsStale(_snapshot))
        {
            _snapshot = await _ctx.Store.GetAsync(_pomPath, ct).ConfigureAwait(false);
            LogInformation($"{PageName}: reloaded POM file '{_snapshot.Path}' because it changed after the page object was created.");
        }

        var definition = _snapshot.Get(elementName);
        ScreenshotTargetRegistry.Set(Page, definition.Selectors().Select(selector => selector.Selector));
        var elementPath = $"{PageName}.{elementName}";
        var selectors = definition.Selectors();
        LogInformation(
            $"Looking for element '{elementPath}' in POM file '{_snapshot.Path}'. " +
            $"Checking locators: {DescribeSelectors(selectors)}");

        var hit = await TryResolveAsync(definition, Options.ElementResolveTimeoutMs, ct, elementPath, "stored").ConfigureAwait(false);

        if (hit is not null)
        {
            ScreenshotTargetRegistry.Set(Page, new[] { hit.Selector });
            var preferred = selectors[0].Strategy;
            if (hit.Strategy != preferred)
                LogWarning(
                    $"'{elementPath}': preferred '{preferred}' locator did not resolve; using '{hit.Strategy}' locator " +
                    $"'{hit.Selector}'. Consider refreshing POM file '{_snapshot.Path}'.");

            return hit.Locator;
        }

        LogWarning($"Element '{elementPath}' was not found using any stored locator in POM file '{_snapshot.Path}'. Starting self-healing.");
        var healed = await HealAsync(elementName, definition, ct).ConfigureAwait(false);
        ScreenshotTargetRegistry.Set(Page, new[] { healed.Selector });
        return healed.Locator;
    }

    // ---------------------------------------------------------------- healing ("ralph loop")

    private async Task<Resolved> HealAsync(string elementName, ElementDefinition failed, CancellationToken ct)
    {
        var options = Options;
        var heal = options.Healing;

        if (!heal.Enabled)
            throw NotFound(elementName, options, 0, "Self-healing is disabled", failed.Selectors().Select(s => s.Selector));

        LogInformation(
            $"Healing element '{PageName}.{elementName}' from POM file '{_snapshot.Path}'. " +
            $"Failed stored locators: {DescribeSelectors(failed.Selectors())}");

        var gate = _ctx.Store.HealLock(_pomPath, elementName);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Another parallel test may have healed this element while we waited for the lock.
            _snapshot = await _ctx.Store.GetAsync(_pomPath, ct).ConfigureAwait(false);
            var current = _snapshot.Get(elementName);

            if (!current.SameLocatorsAs(failed))
            {
                var reused = await TryResolveAsync(
                    current, heal.ValidationTimeoutMs, ct, $"{PageName}.{elementName}", "reloaded stored").ConfigureAwait(false);
                if (reused is not null)
                {
                    LogInformation(
                        $"'{PageName}.{elementName}': using locator '{reused.Selector}' from the updated POM file " +
                        $"'{_snapshot.Path}' (healed by another test; no AI call needed).");
                    return reused;
                }

                failed = current;
            }

            var tried = failed.Selectors().Select(s => s.Selector).ToList();
            var attemptsUsed = 0;

            for (var attempt = 1; attempt <= heal.MaxAttempts; attempt++)
            {
                attemptsUsed = attempt;
                HealingSuggestion? suggestion;
                LogInformation(
                    $"Healing attempt {attempt}/{heal.MaxAttempts} for '{PageName}.{elementName}' in POM file " +
                    $"'{_snapshot.Path}'. Previously failed locators: {string.Join(" | ", tried)}");

                try
                {
                    // Fresh DOM + fresh request every attempt: nothing from earlier attempts except the failed-locator list.
                    var dom = await DomPruner.CaptureAsync(Page, heal.MaxDomChars).ConfigureAwait(false);
                    suggestion = await _ctx.Healer.SuggestAsync(
                        new HealingRequest(PageName, elementName, failed, tried.ToArray(), Page.Url, dom, attempt, heal.MaxAttempts),
                        ct).ConfigureAwait(false);
                }
                catch (HealerUnavailableException ex)
                {
                    LogWarning($"Healer unavailable for '{PageName}.{elementName}' in '{_snapshot.Path}'; giving up. {ex.Message}");
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogWarning($"Healing attempt {attempt}/{heal.MaxAttempts} errored for '{PageName}.{elementName}' in " +
                        $"'{_snapshot.Path}': {ex}");
                    continue;
                }

                if (suggestion is null)
                {
                    LogWarning($"Healing attempt {attempt}/{heal.MaxAttempts} returned no usable suggestion for " +
                        $"'{PageName}.{elementName}' in '{_snapshot.Path}'.");
                    continue;
                }

                var candidate = new ElementDefinition
                {
                    Description = current.Description,
                    Id = Blank(suggestion.Id),
                    Css = Blank(suggestion.Css),
                    XPath = Blank(suggestion.XPath),
                    Text = Blank(suggestion.Text),
                    HealCount = current.HealCount + 1,
                    LastHealedUtc = DateTime.UtcNow
                };

                var validated = await ValidateCandidateAsync(
                    candidate, heal.ValidationTimeoutMs, ct, $"{PageName}.{elementName}", attempt).ConfigureAwait(false);
                if (validated is null)
                {
                    foreach (var s in candidate.Selectors().Select(x => x.Selector).Where(x => !tried.Contains(x)))
                        tried.Add(s);

                    LogWarning($"Healing attempt {attempt}/{heal.MaxAttempts} found no suggested locator resolving to " +
                        $"exactly one element for '{PageName}.{elementName}' in '{_snapshot.Path}'. Suggested locators: " +
                        $"{DescribeSelectors(candidate.Selectors())}. POM file was not updated.");
                    continue;
                }

                _snapshot = await _ctx.Store.UpdateElementAsync(_pomPath, elementName, _ => validated.Definition, ct).ConfigureAwait(false);

                LogWarning(
                    $"POM HEALED '{PageName}.{elementName}' in '{_snapshot.Path}': stored locators no longer resolved. " +
                    $"OLD [{Describe(failed)}] -> NEW [{Describe(validated.Definition)}] " +
                    $"(attempt {attempt}/{heal.MaxAttempts}). Reason: {suggestion.Reasoning ?? "-"}");

                return validated.First;
            }

            throw NotFound(elementName, options, attemptsUsed, "Self-healing did not find a working locator", tried);
        }
        finally
        {
            gate.Release();
        }
    }

    private Exception NotFound(string elementName, FrameworkOptions options, int attempts, string reason, IEnumerable<string> tried)
    {
        var message =
            $"Element '{PageName}.{elementName}' was not found in POM file '{_snapshot.Path}'. {reason}. " +
            $"Attempts used: {attempts}/{options.Healing.MaxAttempts}. Locators tried: {string.Join(" | ", tried)}";

        LogError(message);

        return options.OnElementNotFound == NotFoundOutcome.Inconclusive
            ? new AssertInconclusiveException(message)
            : new ElementNotFoundException(message);
    }

    // ---------------------------------------------------------------- locator probing

    private sealed record Resolved(ILocator Locator, string Strategy, string Selector);

    private sealed record ValidatedCandidate(ElementDefinition Definition, Resolved First);

    /// <summary>Probes every strategy in parallel (so total wait is ~one timeout) but honours id → css → xpath → text priority.</summary>
    private async Task<Resolved?> TryResolveAsync(
        ElementDefinition definition,
        int timeoutMs,
        CancellationToken ct,
        string elementPath,
        string phase)
    {
        var probes = definition.Selectors()
            .Select(s => (Ref: s, Task: ProbeAsync(s, timeoutMs, ct, elementPath, phase)))
            .ToList();

        foreach (var probe in probes)
        {
            if (await probe.Task.ConfigureAwait(false))
                return new Resolved(Page.Locator(probe.Ref.Selector), probe.Ref.Strategy, probe.Ref.Selector);
        }

        return null;
    }

    /// <summary>Keeps only the suggested strategies that really resolve to exactly one element.</summary>
    private async Task<ValidatedCandidate?> ValidateCandidateAsync(
        ElementDefinition candidate,
        int timeoutMs,
        CancellationToken ct,
        string elementPath,
        int attempt)
    {
        var probes = candidate.Selectors()
            .Select(s => (Ref: s, Task: ProbeAsync(s, timeoutMs, ct, elementPath, $"AI suggestion attempt {attempt}")))
            .ToList();

        await Task.WhenAll(probes.Select(p => p.Task)).ConfigureAwait(false);

        var pruned = candidate.Clone();
        pruned.Id = pruned.Css = pruned.XPath = pruned.Text = null;
        Resolved? first = null;

        foreach (var probe in probes)
        {
            if (!probe.Task.Result) continue;

            switch (probe.Ref.Strategy)
            {
                case "id": pruned.Id = probe.Ref.Raw; break;
                case "css": pruned.Css = probe.Ref.Raw; break;
                case "xpath": pruned.XPath = probe.Ref.Raw; break;
                case "text": pruned.Text = probe.Ref.Raw; break;
            }

            first ??= new Resolved(Page.Locator(probe.Ref.Selector), probe.Ref.Strategy, probe.Ref.Selector);
        }

        return first is null ? null : new ValidatedCandidate(pruned, first);
    }

    /// <summary>Returns true once a selector matches exactly one element, or false at the deadline or if invalid.</summary>
    private async Task<bool> ProbeAsync(SelectorRef selector, int timeoutMs, CancellationToken ct, string elementPath, string phase)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var lastCount = 0;
        LogInformation(
            $"Assessing {phase} {selector.Strategy} locator '{selector.Selector}' for element '{elementPath}' " +
            $"in POM file '{_snapshot.Path}' (must match exactly one element).");

        try
        {
            var locator = Page.Locator(selector.Selector);
            while (true)
            {
                lastCount = await locator.CountAsync().ConfigureAwait(false);
                if (lastCount == 1)
                {
                    LogInformation(
                        $"FOUND exactly one element for '{elementPath}' in '{_snapshot.Path}' using " +
                        $"{selector.Strategy} locator '{selector.Selector}'.");
                    return true;
                }

                if (clock.ElapsedMilliseconds >= timeoutMs)
                {
                    LogInformation(
                        $"NOT FOUND as a unique match for '{elementPath}' in '{_snapshot.Path}' using " +
                        $"{selector.Strategy} locator '{selector.Selector}': matched {lastCount} elements " +
                        $"(expected exactly one; timeout {timeoutMs} ms).");
                    return false;
                }

                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogWarning(
                $"Could not assess {phase} {selector.Strategy} locator '{selector.Selector}' for " +
                $"'{elementPath}' in '{_snapshot.Path}' after observing {lastCount} matches: {ex.Message}");
            return false;
        }
    }

    private void LogInformation(string message)
    {
        TestResultLog.Write(Page, "INFO", message);
    }

    private void LogWarning(string message)
    {
        TestResultLog.Write(Page, "WARN", message);
    }

    private void LogError(string message)
    {
        TestResultLog.Write(Page, "ERROR", message);
    }

    private static string DescribeSelectors(IEnumerable<SelectorRef> selectors)
    {
        var descriptions = selectors.Select(selector => $"{selector.Strategy}='{selector.Selector}'").ToArray();
        return descriptions.Length == 0 ? "(no locators configured)" : string.Join(", ", descriptions);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Describe(ElementDefinition d) =>
        $"id={d.Id ?? "-"}, css={d.Css ?? "-"}, xpath={d.XPath ?? "-"}, text={d.Text ?? "-"}";
}
