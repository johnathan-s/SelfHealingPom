using Microsoft.Playwright;
using SelfHealingPom.Core;

namespace SelfHealingPom.Pages;

/// <summary>No locator strings in here: element names map to entries in PageObjects/HomePage.json.</summary>
public sealed class HomePage : JsonPageBase
{
    private HomePage(IPage page, PomContext ctx) : base(page, ctx, nameof(HomePage)) { }

    public static Task<HomePage> CreateAsync(IPage page, PomContext ctx) =>
        InitializeAsync(new HomePage(page, ctx));

    public async Task NavigateAsync() =>
        await Page.GotoAsync(Options.BaseUrl, new PageGotoOptions { WaitUntil = WaitUntilState.Load });

    public Task AssertCategoryFacetVisibleAsync() => ExpectVisibleAsync("CategoryFacetPanel");

    public Task SelectHammerCategoryAsync() => ClickAsync("CategoryHammerOption");

    public Task AssertThorHammerVisibleAsync() => ExpectVisibleAsync("ThorHammerCard");

    public Task OpenThorHammerAsync() => ClickAsync("ThorHammerCard");
}
