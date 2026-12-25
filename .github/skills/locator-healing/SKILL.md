---
name: locator-healing
description: Select stable, unique Playwright locators from the supplied live DOM.
---

# Locator healing rules

- Inspect the DOM as a hierarchy: use the candidate element's tag, attributes, visible text, parent, and ancestor/sibling context.
- Build `id`, `css`, and `xpath` locators from the matching DOM element and its actual ancestry; do not guess unrelated paths.
- Match the element's role in the test using PAGE, ELEMENT, and INTENT. Do not select an element based on matching text alone when its parent/context indicates a different role.
- Preference order is `id`, then `css`, then `xpath`, then `text`. Provide every field you can support; use `null` for the rest.
- `id` is the raw value of the element's `id` attribute, NOT a selector.
- `text` is the exact visible text of the intended element, not a text selector or a description.
- Each locator must match EXACTLY ONE element in the DOM you were given and identify the intended element, not merely a similar element.
- Prefer stable hooks (`id`, `data-test`, `data-testid`, `name`, `aria-label`) over generated or utility class names; use exact text only when it is a reliable unique identifier.
- Avoid positional selectors (`nth-child`, `[3]`) unless there is no alternative.
- CSS may use Playwright extensions such as `:has-text()` and `:text-is()`. XPath must start with `//`.
- NEVER repeat a locator listed under FAILED.
- If no candidate can be confidently matched to the intended element, return all locator fields null and explain why in `reasoning`.
