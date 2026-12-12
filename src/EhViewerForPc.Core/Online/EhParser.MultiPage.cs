using System.Text.Json;

namespace EhViewerForPc.Core.Online;

public static partial class EhParser
{
    public static IReadOnlyList<EhPageRef> ParseMultiPageTokens(string html, EhSite site, long gid, int expected)
    {
        const string marker = "var imagelist";
        int index = html.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0 || gid <= 0) return [];
        var assignment = html.AsSpan(index + marker.Length).TrimStart();
        if (assignment.IsEmpty || assignment[0] != '=') return [];
        assignment = assignment[1..].TrimStart();
        int end = assignment.IndexOf(';');
        if (end <= 0) return [];
        try
        {
            using var json = JsonDocument.Parse(assignment[..end].ToString());
            if (json.RootElement.ValueKind != JsonValueKind.Array ||
                expected > 0 && json.RootElement.GetArrayLength() != expected) return [];
            var result = new List<EhPageRef>();
            foreach (var entry in json.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("k", out var value) ||
                    value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 64 } hash ||
                    !hash.All(char.IsAsciiLetterOrDigit)) return [];
                int page = result.Count + 1;
                result.Add(new() { Hash = hash, Gid = gid, Page = page, PageUrl = $"{EhUrls.Base(site)}/s/{hash}/{gid}-{page}" });
            }
            return result;
        }
        catch (JsonException) { return []; }
    }
}
