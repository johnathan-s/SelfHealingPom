using System.Text.RegularExpressions;
using Microsoft.Playwright;
using SelfHealingPom.Core;

namespace SelfHealingPom.Pages;

public sealed class ProductPage : JsonPageBase
{
    private ProductPage(IPage page, PomContext ctx) : base(page, ctx, nameof(ProductPage)) { }

    public static Task<ProductPage> CreateAsync(IPage page, PomContext ctx) =>
        InitializeAsync(new ProductPage(page, ctx));

    public async Task AssertLoadedAsync(string expectedProductName)
    {
        // The listing page also has product-name elements, so wait for the route change first.
        await Assertions.Expect(Page).ToHaveURLAsync(new Regex("/product/"));

        var heading = await ElementAsync("ProductHeading");
        await Assertions.Expect(heading).ToBeVisibleAsync();
        await Assertions.Expect(heading).ToHaveTextAsync(expectedProductName);
    }
}
