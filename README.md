# SelfHealingPom

Playwright + MSTest (.NET 11) with a **JSON-driven, self-healing page-object model**.
Page classes contain no locator strings. Locators live in one JSON file per page; if a stored locator no
longer resolves, an AI is asked for a replacement, the JSON is updated, a warning is logged, and the test continues.

## Run it

```bash
cd SelfHealingPom
dotnet build
dotnet test                                   # everything (browser is auto-installed on first run)
dotnet test --filter TestCategory=E2E         # the practicesoftwaretesting.com scenario only
dotnet test --filter TestCategory=Offline     # healing machinery only: local HTML + fake AI, no network, no API key
dotnet test --logger trx --results-directory TestResults  # write test output, including locator diagnostics, to TRX
```

Healing diagnostics are written through MSTest `TestContext` and included in each test's output in the generated
`.trx` report. The TRX logger must be enabled with `--logger trx`; otherwise the messages are available through the
test runner's output but no TRX file is generated.

If auto-install fails (Linux CI), run once: `pwsh SelfHealingPom.Tests/bin/Debug/net11.0/playwright.ps1 install --with-deps chromium`.

AI healing uses the local Ollama server. Install Ollama, download the configured model with
`ollama pull qwen3.8:latest`, and ensure Ollama is running at `http://localhost:11434` (start it with `ollama serve`
if it is not already running). The healer sends page DOM to that local server; no API key or external AI service is used.
The browser runs headless by default; set `PWPOM_Framework__Headless=false` to watch it work. Failure screenshots are
enabled by default. Set `PWPOM_Framework__CaptureScreenshotOnError=false` to disable them, or set
`PWPOM_Framework__FailureScreenshotMode=HighlightElement` to capture the viewport with the most recently targeted
POM element highlighted. `FullPage` captures the entire page instead.

## Layout

| Path | Purpose |
|---|---|
| `testsettings.json` | All configuration (see below). Reloads on change; env overrides use prefix `PWPOM_` and `__`, e.g. `PWPOM_Framework__Healing__MaxAttempts=5` |
| `PageObjects/*.json` | One POM file per page: `description` + `id` / `css` / `xpath` / `text` per element |
| `.github/agents/locator-healer.agent.md` | AI agent persona and response format |
| `.github/skills/locator-healing/SKILL.md` | Locator matching and selector-writing rules |
| `Core/PomFileStore.cs` | Shared cache, per-file `SemaphoreSlim`, atomic writes, version stamps, per-element heal lock |
| `Core/JsonPageBase.cs` | Resolve (id → css → xpath → exact text), report locator match counts and healing steps in MSTest output |
| `Core/AgenticElementHealer.cs` | Microsoft Agent Framework healer: one stateless provider request per attempt |
| `Hooks/AssemblyHooks.cs` | Loads config, builds shared services, starts one browser (`[AssemblyInitialize]`/`[AssemblyCleanup]`) |
| `Hooks/PlaywrightTestBase.cs` | Per-test: re-reads config, new isolated context/page, screenshot on failure |
| `Hooks/TestResultLog.cs` | Routes page-object diagnostics through MSTest `TestContext` to the owning test's TRX output, consolidating identical messages from parallel page lookups |
| `Tests/ProductNavigationTests.cs` | The 4-step Thor Hammer scenario |
| `Tests/SelfHealingTests.cs` | Offline tests: heal+persist, 4 parallel tests → 1 AI call, exhausted → Fail, exhausted → Inconclusive |

## Configuration (`Framework` section)

| Key | Meaning |
|---|---|
| `OnElementNotFound` | Outcome when an element remains unresolved after healing attempts (or healing is disabled): `Fail` preserves the current failing-test behavior; `Inconclusive` reports the test as inconclusive. A successfully healed element does not change the test outcome. |
| `Headless` | Run the configured browser without a visible window; set `false` to watch tests interact with the page |
| `CaptureScreenshotOnError` | Save a screenshot in the test results directory for a non-passing test |
| `FailureScreenshotMode` | `FullPage` captures the entire page; `HighlightElement` scrolls to and highlights the most recently targeted POM element in the viewport |
| `Pages` | page name → POM file path (one file per page) |
| `PomRootDirectory` | base folder for those paths, relative to the test output directory; this project uses `../../../` to point to the source project root |
| `ElementResolveTimeoutMs` | how long stored locators get before healing starts |
| `Healing.Enabled` / `MaxAttempts` | ralph-loop switch and limit |
| `Healing.ValidationTimeoutMs` | time an AI suggestion gets to resolve to exactly one element |
| `Healing.MaxDomChars` | cap on the pruned DOM sent per attempt |
| `Healing.Provider` | LLM provider: `Ollama` or `OpenAI` |
| `Healing.Model`, `Healing.Endpoint` | Model and provider endpoint |
| `Healing.ApiKeyEnvironmentVariable` | Environment variable containing the OpenAI API key |
| `Healing.AgentPromptPath` / `SkillsPromptPath` | Paths to the separate agent persona and healing skills prompt files |

The configured model is sent as the `model` field in every Ollama request. For example, to use another model,
set `"Model": "llama3.2:latest"` under `Framework.Healing` in `testsettings.json`, or override it with
`PWPOM_Framework__Healing__Model=llama3.2:latest`. Make sure the model is available locally with
`ollama pull llama3.2:latest`.

To use OpenAI instead of Ollama:

```json
"Provider": "OpenAI",
"Model": "gpt-4.1-mini",
"Endpoint": "https://api.openai.com/v1",
"ApiKeyEnvironmentVariable": "OPENAI_API_KEY"
```

Set the API key in the environment variable named by `ApiKeyEnvironmentVariable`. The key is not stored in
`testsettings.json`.

For example, to keep unresolved elements failing as usual:

```json
"OnElementNotFound": "Fail"
```

To mark a test inconclusive if healing cannot resolve the element:

```json
"OnElementNotFound": "Inconclusive"
```

The same setting can be overridden with `PWPOM_Framework__OnElementNotFound=Inconclusive`.

## How healing works

1. Each locator strategy (id, css, xpath, exact text) must resolve to **exactly one** element; they are probed in parallel and honoured in that priority order.
2. None resolves → take the heal lock for that element. If another parallel test already healed it, reuse that result (no AI call).
3. Ralph loop, up to `MaxAttempts`: every attempt is a brand-new request containing the element's page/name/description, the list of locators that already failed, and a pruned DOM. The model is instructed to inspect the candidate's attributes, text, and parent/ancestor/sibling context to match the element's role in the test. Nothing else accumulates, so context stays small.
4. A suggestion is kept only if its strategies resolve to exactly one element; unusable strategies are dropped before saving. The file is written atomically, `healCount`/`lastHealedUtc` are updated, and a `POM HEALED` warning logs old → new.
5. Exhausted → `Fail` or `Inconclusive` per config.

## Caveats

* **Healing validates "resolves to one element", not "is the right element".** The model uses the element description and DOM context to judge intent, but that judgment is not guaranteed. Review `POM HEALED` warnings and the changed JSON before committing.
* The pruned DOM of the page under test is sent to the AI provider. Don't enable this against pages with sensitive data.
* This project's `PomRootDirectory` points from `bin/<Configuration>/<TFM>` back to the source project root, so healing updates `PageObjects/*.json` directly and those changes can be checked in without copying files or rebuilding. If tests run from a different output layout, configure `PomRootDirectory` to the intended POM folder.
* Seed selectors for practicesoftwaretesting.com were written from knowledge of the site, not verified against the live DOM. If one is wrong, that is exactly what the healer is for.
