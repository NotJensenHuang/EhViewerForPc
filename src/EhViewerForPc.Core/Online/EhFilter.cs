using EhViewerForPc.Core.Models;

namespace EhViewerForPc.Core.Online;

/// <summary>
/// Gallery list filtering, mirroring EhViewer's include/exclude rules.
///
/// Exclude rules hide a gallery as soon as one matches. When at least one
/// include rule is enabled, a gallery must match one of them; this lets a user
/// keep a list focused on a tag or uploader without blocking everything else.
/// </summary>
public static class EhFilter
{
    public static bool IsVisible(EhGallerySummary item, IReadOnlyList<FilterRule>? rules)
    {
        if (rules is null || rules.Count == 0) return true;

        bool hasInclude = false;
        bool includeHit = false;

        foreach (FilterRule rule in rules)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Text)) continue;
            if (rule.Include) hasInclude = true;

            if (!Matches(item, rule)) continue;
            if (!rule.Include) return false;
            includeHit = true;
        }

        return !hasInclude || includeHit;
    }

    private static bool Matches(EhGallerySummary item, FilterRule rule)
    {
        string needle = rule.Text.Trim();
        return rule.Target switch
        {
            FilterTarget.Title => item.Title.Contains(needle, StringComparison.OrdinalIgnoreCase),
            FilterTarget.Uploader => item.Uploader.Equals(needle, StringComparison.OrdinalIgnoreCase),
            _ => MatchesTag(item, needle),
        };
    }

    private static bool MatchesTag(EhGallerySummary item, string needle)
    {
        int separator = needle.IndexOf(':');
        foreach (string tag in item.Tags)
        {
            if (tag.Equals(needle, StringComparison.OrdinalIgnoreCase)) return true;
            int colon = tag.IndexOf(':');
            if (colon < 0) continue;
            if (separator < 0 && tag.AsSpan(colon + 1).Trim().Equals(needle, StringComparison.OrdinalIgnoreCase)) return true;
            if (separator > 0 && separator == needle.Length - 1 &&
                tag.AsSpan(0, colon).Equals(needle.AsSpan(0, separator), StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
