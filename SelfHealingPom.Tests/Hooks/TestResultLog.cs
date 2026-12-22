using System.Runtime.CompilerServices;
using Microsoft.Playwright;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SelfHealingPom.Hooks;

internal static class TestResultLog
{
    private sealed class TestLogState
    {
        public HashSet<string> WrittenMessages { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> RepeatedMessages { get; } = new(StringComparer.Ordinal);
    }

    private static readonly ConditionalWeakTable<IBrowserContext, TestContext> Contexts = new();
    private static readonly ConditionalWeakTable<TestContext, TestLogState> TestLogs = new();
    private static readonly object Gate = new();

    public static void Register(IBrowserContext context, TestContext testContext)
    {
        lock (Gate)
        {
            Contexts.Remove(context);
            Contexts.Add(context, testContext);
        }
    }

    public static void Unregister(IBrowserContext context)
    {
        lock (Gate)
        {
            if (Contexts.TryGetValue(context, out var testContext) &&
                TestLogs.TryGetValue(testContext, out var state))
            {
                foreach (var repeated in state.RepeatedMessages)
                {
                    var separator = repeated.Key.IndexOf('\0');
                    var level = repeated.Key[..separator];
                    var message = repeated.Key[(separator + 1)..];
                    testContext.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss.fff} {level}] Repeated {repeated.Value} additional times: {message}");
                }

                TestLogs.Remove(testContext);
            }

            Contexts.Remove(context);
        }
    }

    public static void Write(IPage page, string level, string message)
    {
        lock (Gate)
        {
            if (!Contexts.TryGetValue(page.Context, out var testContext))
                return;

            var state = TestLogs.GetValue(testContext, _ => new TestLogState());
            var key = $"{level}\0{message}";
            if (state.WrittenMessages.Add(key))
            {
                testContext.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss.fff} {level}] {message}");
                return;
            }

            state.RepeatedMessages.TryGetValue(key, out var repeatCount);
            state.RepeatedMessages[key] = repeatCount + 1;
        }
    }
}
