using Microsoft.Playwright;

namespace SelfHealingPom.Core;

/// <summary>Produces a compact copy of the live DOM (no scripts/styles/svg, only locator-relevant attributes).</summary>
public static class DomPruner
{
    private const string Script = @"() => {
  const keep = new Set(['id','class','name','type','href','role','placeholder','value','for','title','alt']);
  const root = document.body.cloneNode(true);
  root.querySelectorAll('script,style,svg,noscript,iframe,link,meta,template').forEach(n => n.remove());
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_COMMENT);
  const comments = [];
  while (walker.nextNode()) comments.push(walker.currentNode);
  comments.forEach(c => c.remove());
  root.querySelectorAll('*').forEach(el => {
    for (const attr of Array.from(el.attributes)) {
      if (!keep.has(attr.name) && !attr.name.startsWith('data-') && !attr.name.startsWith('aria-')) el.removeAttribute(attr.name);
    }
  });
  return root.innerHTML.replace(/\s+/g, ' ').trim();
}";

    public static async Task<string> CaptureAsync(IPage page, int maxChars)
    {
        var html = await page.EvaluateAsync<string>(Script).ConfigureAwait(false) ?? "";
        return html.Length <= maxChars ? html : html[..maxChars] + " …[truncated]";
    }
}
