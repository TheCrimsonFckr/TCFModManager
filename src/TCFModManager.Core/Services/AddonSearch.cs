using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// OPEN-36: which addons a Browse search matches, on the same fields and rules as a mod - name, slug,
// and teaser unless Title only; "@name" against the owner and co-authors. No search text matches
// nothing, so the Addons strip only appears while searching.
//
public static class AddonSearch
{
    public static List<Addon> Match(IEnumerable<Addon> addons, string? query, bool titleOnly)
    {
        var text = query?.Trim() ?? string.Empty;
        if (text.Length == 0) return [];

        if (text.StartsWith('@'))
        {
            var author = text[1..].Trim();
            return author.Length == 0
                ? []
                : [.. addons.Where(a => Contains(a.Owner?.Name, author)
                    || (a.AdditionalAuthors?.Any(o => Contains(o.Name, author)) ?? false))];
        }

        return [.. addons.Where(a => IsMatch(a, text, titleOnly))];
    }

    // One addon against search text, "@name" included. No text matches every addon.
    public static bool IsMatch(Addon addon, string? query, bool titleOnly)
    {
        var text = query?.Trim() ?? string.Empty;
        if (text.Length == 0) return true;

        if (text.StartsWith('@'))
        {
            var author = text[1..].Trim();
            return author.Length == 0
                || Contains(addon.Owner?.Name, author)
                || (addon.AdditionalAuthors?.Any(o => Contains(o.Name, author)) ?? false);
        }

        return Contains(addon.Name, text) || Contains(addon.Slug, text) || (!titleOnly && Contains(addon.Teaser, text));
    }

    private static bool Contains(string? haystack, string needle) =>
        haystack?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false;
}
