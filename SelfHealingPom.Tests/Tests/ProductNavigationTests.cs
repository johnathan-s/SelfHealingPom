using Microsoft.VisualStudio.TestTools.UnitTesting;
using SelfHealingPom.Hooks;
using SelfHealingPom.Pages;

namespace SelfHealingPom.Tests;

[TestClass]
public class ProductNavigationTests : PlaywrightTestBase
{
    [TestMethod]
    [TestCategory("E2E")]
    public async Task HammerCategory_ThorHammer_OpensProductDetailPage()
    {
        var home = await HomePage.CreateAsync(Page, PomCtx);

        // Step 1: navigate and wait for load -> homepage renders, category facet panel visible in the left sidebar.
        await home.NavigateAsync();
        await home.AssertCategoryFacetVisibleAsync();

        // Step 2: click 'Hammer' in the category facet -> listing refreshes, 'Thor Hammer' card visible.
        await home.SelectHammerCategoryAsync();
        await home.AssertThorHammerVisibleAsync();

        // Step 3: click the 'Thor Hammer' card -> navigates to the product page, which renders.
        await home.OpenThorHammerAsync();
        var product = await ProductPage.CreateAsync(Page, PomCtx);
        await product.AssertLoadedAsync("Thor Hammer");
    }
}
