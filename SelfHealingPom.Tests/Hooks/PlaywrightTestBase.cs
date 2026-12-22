using Microsoft.Playwright;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SelfHealingPom.Configuration;
using SelfHealingPom.Core;

namespace SelfHealingPom.Hooks;

/// <summary>Per-test hooks: re-reads the configuration, gives each test its own browser context, screenshots on failure.</summary>
public abstract class PlaywrightTestBase
{
    public TestContext TestContext { get; set; } = null!;

    protected FrameworkOptions Options { get; private set; } = null!;
    protected PomContext PomCtx { get; private set; } = null!;
    protected IBrowserContext Context { get; private set; } = null!;
    protected IPage Page { get; private set; } = null!;

    [TestInitialize]
    public async Task BeforeTestAsync()
    {
        Options = AssemblyHooks.CurrentOptions(); // fresh snapshot of the config for this test
        PomCtx = AssemblyHooks.SharedPom;

        Context = await AssemblyHooks.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1440, Height = 900 }
        });
        Context.SetDefaultNavigationTimeout(Options.NavigationTimeoutMs);
        Page = await Context.NewPageAsync();
        TestResultLog.Register(Context, TestContext);
    }

    [TestCleanup]
    public async Task AfterTestAsync()
    {
        try
        {
            if (Options.CaptureScreenshotOnError &&
                TestContext.CurrentTestOutcome != UnitTestOutcome.Passed &&
                Page is not null &&
                TestContext.TestResultsDirectory is not null)
            {
                var file = Path.Combine(TestContext.TestResultsDirectory, $"{TestContext.TestName}.png");
                try
                {
                    if (Options.FailureScreenshotMode == FailureScreenshotMode.HighlightElement)
                        await HighlightErrorElementAsync();

                    await Page.ScreenshotAsync(new PageScreenshotOptions
                    {
                        Path = file,
                        FullPage = Options.FailureScreenshotMode == FailureScreenshotMode.FullPage
                    });
                    TestContext.AddResultFile(file);
                }
                catch (Exception ex)
                {
                    TestContext.WriteLine($"Failure screenshot could not be captured: {ex.Message}");
                }
            }
        }
        finally
        {
            try
            {
                if (Context is not null)
                    await Context.CloseAsync();
            }
            finally
            {
                if (Context is not null)
                    TestResultLog.Unregister(Context);
            }
        }
    }

    private async Task HighlightErrorElementAsync()
    {
        if (!ScreenshotTargetRegistry.TryGet(Page, out var selectors))
        {
            TestContext.WriteLine("No POM element was recorded to highlight; capturing the current viewport.");
            return;
        }

        foreach (var selector in selectors)
        {
            try
            {
                var locator = Page.Locator(selector);
                if (await locator.CountAsync() != 1)
                    continue;

                await locator.ScrollIntoViewIfNeededAsync();
                await locator.HighlightAsync();
                return;
            }
            catch (Exception ex)
            {
                TestContext.WriteLine($"Could not highlight screenshot target '{selector}': {ex.Message}");
            }
        }

        TestContext.WriteLine("No recorded POM locator resolved to one element; capturing the current viewport.");
    }
}
