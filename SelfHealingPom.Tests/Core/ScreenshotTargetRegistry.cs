using System.Runtime.CompilerServices;
using Microsoft.Playwright;

namespace SelfHealingPom.Core;

internal static class ScreenshotTargetRegistry
{
    private sealed record Target(IReadOnlyList<string> Selectors);

    private static readonly ConditionalWeakTable<IPage, Target> Targets = new();
    private static readonly object Gate = new();

    public static void Set(IPage page, IEnumerable<string> selectors)
    {
        var target = new Target(selectors.ToArray());
        lock (Gate)
        {
            Targets.Remove(page);
            Targets.Add(page, target);
        }
    }

    public static bool TryGet(IPage page, out IReadOnlyList<string> selectors)
    {
        lock (Gate)
        {
            if (Targets.TryGetValue(page, out var target))
            {
                selectors = target.Selectors;
                return true;
            }
        }

        selectors = Array.Empty<string>();
        return false;
    }
}
