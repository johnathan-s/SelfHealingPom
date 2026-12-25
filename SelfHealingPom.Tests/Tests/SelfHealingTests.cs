using System.Text.Json;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SelfHealingPom.Configuration;
using SelfHealingPom.Core;
using SelfHealingPom.Hooks;

namespace SelfHealingPom.Tests;

/// <summary>
/// Offline tests of the self-healing machinery: a local HTML page, a deliberately stale POM file in a temp folder
/// and a fake healer instead of the real AI. They need a browser but no network and no API key.
/// </summary>
[TestClass]
public class SelfHealingTests : PlaywrightTestBase
{
    private const string Html =
        "<html><body><h1>Demo</h1><button id=\"submit-v2\" data-test=\"submit\">Go</button></body></html>";

    private const string StalePom = @"{
  ""page"": ""DemoPage"",
  ""elements"": {
    ""SubmitButton"": {
      ""description"": ""The primary submit button"",
      ""id"": ""submit-v1"",
      ""css"": ""#legacy-submit"",
      ""xpath"": ""//button[@id='legacy-submit']""
    }
  }
}";

    private static readonly HealingSuggestion Good =
        new("submit-v2", "[data-test=\"submit\"]", "//button[@data-test='submit']", "button now has id submit-v2");

    private static readonly HealingSuggestion Bad = new("nope", "#nope", "//nope", "wrong guess");

    [TestMethod, TestCategory("Offline")]
    public async Task OllamaHealer_UsesConfiguredModelAndParsesChatResponse()
    {
        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual(new Uri("http://localhost:11434/api/chat"), request.RequestUri);

            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.AreEqual("custom-ollama-model:latest", body.RootElement.GetProperty("model").GetString());
            Assert.IsFalse(body.RootElement.GetProperty("stream").GetBoolean());
            Assert.AreEqual(JsonValueKind.Object, body.RootElement.GetProperty("format").ValueKind);
            Assert.AreEqual(2, body.RootElement.GetProperty("messages").GetArrayLength());
            var messages = body.RootElement.GetProperty("messages");
            StringAssert.Contains(messages[0].GetProperty("content").GetString()!, "parent, and ancestor/sibling context");
            StringAssert.Contains(messages[0].GetProperty("content").GetString()!, "\"text\": string|null");
            StringAssert.Contains(messages[1].GetProperty("content").GetString()!, "INTENT: submit button");
            StringAssert.Contains(messages[1].GetProperty("content").GetString()!, "LIVE DOM");

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    message = new
                    {
                        role = "assistant",
                        content = "{\"id\":\"submit-v2\",\"css\":\"[data-test=submit]\",\"xpath\":null,\"reasoning\":\"stable test id\"}"
                    },
                    done = true
                }))
            };
        });

        using var http = new HttpClient(handler);
        var healer = new AgenticElementHealer(
            http,
            () => new HealingOptions { Model = "custom-ollama-model:latest" },
            NullLogger.Instance);
        var request = new HealingRequest(
            "DemoPage",
            "SubmitButton",
            new ElementDefinition { Description = "submit button", Id = "submit-v1" },
            new[] { "css=[id=\"submit-v1\"]" },
            "http://localhost/",
            "<button id=\"submit-v2\">Go</button>",
            1,
            3);

        var suggestion = await healer.SuggestAsync(request, CancellationToken.None);

        Assert.IsNotNull(suggestion);
        Assert.AreEqual("submit-v2", suggestion.Id);
        Assert.AreEqual("[data-test=submit]", suggestion.Css);
        Assert.AreEqual("stable test id", suggestion.Reasoning);
    }

    [TestMethod, TestCategory("Offline")]
    public async Task BrokenLocator_IsHealed_Persisted_AndReusedWithoutAnotherAiCall()
    {
        using var h = Harness.Create(NotFoundOutcome.Fail, maxAttempts: 3, _ => Good);
        await Page.SetContentAsync(Html);

        var demo = await DemoPage.CreateAsync(Page, h.Ctx);
        var button = await demo.SubmitButtonAsync();
        await Assertions.Expect(button).ToHaveTextAsync("Go");

        Assert.AreEqual(1, h.Healer.Calls);

        var saved = h.ReadPom().Elements["SubmitButton"];
        Assert.AreEqual("submit-v2", saved.Id);
        Assert.AreEqual(1, saved.HealCount);
        Assert.IsNotNull(saved.LastHealedUtc);

        // A second page object (think: another test) uses the healed file; the AI is not called again.
        var other = await DemoPage.CreateAsync(Page, h.Ctx);
        await other.SubmitButtonAsync();
        Assert.AreEqual(1, h.Healer.Calls);
    }

    [TestMethod, TestCategory("Offline")]
    public async Task BrokenLocator_CanBeHealedWithExactText()
    {
        using var h = Harness.Create(NotFoundOutcome.Fail, maxAttempts: 1, _ => new HealingSuggestion(
            Id: null,
            Css: null,
            XPath: null,
            Text: "Go"));
        await Page.SetContentAsync(Html);

        var demo = await DemoPage.CreateAsync(Page, h.Ctx);
        var button = await demo.SubmitButtonAsync();
        await Assertions.Expect(button).ToHaveTextAsync("Go");

        Assert.AreEqual("Go", h.ReadPom().Elements["SubmitButton"].Text);
    }

    [TestMethod, TestCategory("Offline")]
    public async Task DomSnapshot_PreservesAncestorStructureAndLocatorAttributes()
    {
        await Page.SetContentAsync(
            "<section data-context=\"checkout\"><button aria-controls=\"panel-x\" data-qa=\"submit\">Continue</button></section>");

        var dom = await DomPruner.CaptureAsync(Page, 1_000);

        StringAssert.Contains(dom, "<section data-context=\"checkout\">");
        StringAssert.Contains(dom, "aria-controls=\"panel-x\"");
        StringAssert.Contains(dom, "data-qa=\"submit\"");
        StringAssert.Contains(dom, ">Continue</button>");
    }

    [TestMethod, TestCategory("Offline")]
    public async Task InvalidSuggestion_DoesNotUpdatePom_AndOnlyValidatedLocatorsArePersisted()
    {
        var pomRemainedUnchangedBeforeValidSuggestion = false;
        var pomPath = string.Empty;
        using var h = Harness.Create(NotFoundOutcome.Fail, maxAttempts: 2, attempt =>
        {
            if (attempt == 1) return Bad;

            pomRemainedUnchangedBeforeValidSuggestion = File.ReadAllText(pomPath).Equals(StalePom, StringComparison.Ordinal);
            return new HealingSuggestion("nope", "[data-test=\"submit\"]", "//nope", "only css locator is valid");
        });
        pomPath = h.PomPath;

        await Page.SetContentAsync(Html);
        var demo = await DemoPage.CreateAsync(Page, h.Ctx);
        await demo.SubmitButtonAsync();

        Assert.IsTrue(pomRemainedUnchangedBeforeValidSuggestion, "The failed candidate must not modify the POM before the next suggestion.");

        var saved = h.ReadPom().Elements["SubmitButton"];
        Assert.IsNull(saved.Id, "An invalid id locator must not be written to the POM.");
        Assert.AreEqual("[data-test=\"submit\"]", saved.Css);
        Assert.IsNull(saved.XPath, "An invalid XPath locator must not be written to the POM.");
        Assert.AreEqual(1, saved.HealCount);
    }

    [TestMethod, TestCategory("Offline")]
    public async Task ParallelTests_HittingSameBrokenElement_TriggerExactlyOneAiCall()
    {
        using var h = Harness.Create(NotFoundOutcome.Fail, maxAttempts: 3, _ => Good);

        var pages = new List<IPage>();
        for (var i = 0; i < 4; i++)
        {
            var p = await Context.NewPageAsync();
            await p.SetContentAsync(Html);
            pages.Add(p);
        }

        await Task.WhenAll(pages.Select(async p =>
        {
            var demo = await DemoPage.CreateAsync(p, h.Ctx);
            var button = await demo.SubmitButtonAsync();
            await Assertions.Expect(button).ToHaveTextAsync("Go");
        }));

        Assert.AreEqual(1, h.Healer.Calls, "The heal lock should let one test call the AI and the rest reuse its result.");
    }

    [TestMethod, TestCategory("Offline")]
    public async Task WhenAllAttemptsFail_ElementNotFoundException_IsThrown_AndPomIsUntouched()
    {
        using var h = Harness.Create(NotFoundOutcome.Fail, maxAttempts: 3, _ => Bad);
        await Page.SetContentAsync(Html);
        var demo = await DemoPage.CreateAsync(Page, h.Ctx);

        await Assert.ThrowsExactlyAsync<ElementNotFoundException>(() => demo.SubmitButtonAsync());

        Assert.AreEqual(3, h.Healer.Calls, "MaxAttempts is the ralph-loop limit.");
        Assert.AreEqual(StalePom, File.ReadAllText(h.PomPath));
    }

    [TestMethod, TestCategory("Offline")]
    public async Task WhenConfiguredInconclusive_ExhaustedHealing_ThrowsAssertInconclusive()
    {
        using var h = Harness.Create(NotFoundOutcome.Inconclusive, maxAttempts: 2, _ => null);
        await Page.SetContentAsync(Html);
        var demo = await DemoPage.CreateAsync(Page, h.Ctx);

        await Assert.ThrowsExactlyAsync<AssertInconclusiveException>(() => demo.SubmitButtonAsync());
        Assert.AreEqual(2, h.Healer.Calls);
    }

    // ------------------------------------------------------------------ helpers

    private sealed class DemoPage : JsonPageBase
    {
        private DemoPage(IPage page, PomContext ctx) : base(page, ctx, "DemoPage") { }

        public static Task<DemoPage> CreateAsync(IPage page, PomContext ctx) => InitializeAsync(new DemoPage(page, ctx));

        public Task<ILocator> SubmitButtonAsync() => ElementAsync("SubmitButton");
    }

    private sealed class FakeHealer : IElementHealer
    {
        private readonly Func<int, HealingSuggestion?> _respond;
        private int _calls;

        public FakeHealer(Func<int, HealingSuggestion?> respond) => _respond = respond;

        public int Calls => Volatile.Read(ref _calls);

        public async Task<HealingSuggestion?> SuggestAsync(HealingRequest request, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref _calls);
            await Task.Delay(200, ct); // widen the window so parallel callers genuinely overlap
            return _respond(n);
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
            _send = send;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _send(request, cancellationToken);
    }

    private sealed class Harness : IDisposable
    {
        private readonly string _dir;

        private Harness(string dir, PomContext ctx, FakeHealer healer)
        {
            _dir = dir;
            Ctx = ctx;
            Healer = healer;
        }

        public PomContext Ctx { get; }
        public FakeHealer Healer { get; }
        public string PomPath => Path.Combine(_dir, "DemoPage.json");

        public static Harness Create(NotFoundOutcome outcome, int maxAttempts, Func<int, HealingSuggestion?> respond)
        {
            var dir = Directory.CreateTempSubdirectory("selfhealing-pom-").FullName;
            File.WriteAllText(Path.Combine(dir, "DemoPage.json"), StalePom);

            var options = new FrameworkOptions
            {
                OnElementNotFound = outcome,
                ElementResolveTimeoutMs = 300,
                Pages = { ["DemoPage"] = "DemoPage.json" },
                Healing = { Enabled = true, MaxAttempts = maxAttempts, ValidationTimeoutMs = 300 }
            };

            var healer = new FakeHealer(respond);
            var store = new PomFileStore(dir, NullLogger.Instance);
            return new Harness(dir, new PomContext(store, healer, () => options, NullLogger.Instance), healer);
        }

        public PomFile ReadPom() =>
            JsonSerializer.Deserialize<PomFile>(File.ReadAllText(PomPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
