using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SelfHealingPom.Configuration;
using SelfHealingPom.Core;

[assembly: Parallelize(Workers = 4, Scope = ExecutionScope.MethodLevel)]

namespace SelfHealingPom.Hooks;

/// <summary>
/// Runs once per test run: loads testsettings.json (with reload-on-change + env overrides), builds the shared
/// POM store / healer, and starts one browser that every parallel test gets its own isolated context from.
/// </summary>
[TestClass]
public sealed class AssemblyHooks
{
    private static ServiceProvider? _services;
    private static IOptionsMonitor<FrameworkOptions>? _monitor;
    private static IPlaywright? _playwright;
    private static HttpClient? _http;

    public static IBrowser Browser { get; private set; } = null!;
    public static PomContext SharedPom { get; private set; } = null!;

    /// <summary>Latest configuration. Called at the start of every test, so edits to testsettings.json apply to later tests.</summary>
    public static FrameworkOptions CurrentOptions() => _monitor!.CurrentValue;

    [AssemblyInitialize]
    public static async Task InitializeAsync(TestContext _)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("testsettings.json", optional: false, reloadOnChange: true)
            .AddEnvironmentVariables(prefix: "PWPOM_") // e.g. PWPOM_Framework__Healing__Enabled=false
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(b => b
            .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; })
            .SetMinimumLevel(LogLevel.Information));
        services.AddOptions<FrameworkOptions>().Bind(configuration.GetSection(FrameworkOptions.SectionName));

        _services = services.BuildServiceProvider();
        _monitor = _services.GetRequiredService<IOptionsMonitor<FrameworkOptions>>();
        var loggers = _services.GetRequiredService<ILoggerFactory>();

        var options = _monitor.CurrentValue;

        if (options.AutoInstallBrowsers)
        {
            var exitCode = Microsoft.Playwright.Program.Main(new[] { "install", options.Browser });
            if (exitCode != 0)
                throw new InvalidOperationException($"'playwright install {options.Browser}' failed with exit code {exitCode}.");
        }

        var root = string.IsNullOrWhiteSpace(options.PomRootDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(options.PomRootDirectory, AppContext.BaseDirectory);

        _http = new HttpClient();
        var store = new PomFileStore(root, loggers.CreateLogger("PomFileStore"));
        var healer = new AgenticElementHealer(_http, () => _monitor.CurrentValue.Healing, loggers.CreateLogger("AgenticElementHealer"));
        SharedPom = new PomContext(store, healer, () => _monitor.CurrentValue, loggers.CreateLogger("SelfHealingPom"));

        Assertions.SetDefaultExpectTimeout(10_000);

        _playwright = await Playwright.CreateAsync();
        var browserType = options.Browser.ToLowerInvariant() switch
        {
            "firefox" => _playwright.Firefox,
            "webkit" => _playwright.Webkit,
            _ => _playwright.Chromium
        };

        Browser = await browserType.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = options.Headless,
            SlowMo = options.SlowMoMs
        });
    }

    [AssemblyCleanup]
    public static async Task CleanupAsync()
    {
        if (Browser is not null) await Browser.CloseAsync();
        _playwright?.Dispose();
        _http?.Dispose();
        if (_services is not null) await _services.DisposeAsync();
    }
}
