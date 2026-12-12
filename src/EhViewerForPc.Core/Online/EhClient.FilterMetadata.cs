using System.Text.Json;
using System.Text.Json.Nodes;
using EhViewerForPc.Core.Models;

namespace EhViewerForPc.Core.Online;

public sealed partial class EhClient
{
    /// <summary>按当前过滤、标题偏好或标签菜单的需要补齐字段。</summary>
    public async Task<int> FillFilterMetadataAsync(EhGalleryListPage page, IReadOnlyList<FilterRule> filters, CancellationToken token,
        bool japanese = false, bool requireTags = false)
    {
        bool tags = requireTags, uploader = false;
        foreach (var rule in filters)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Text)) continue;
            tags |= rule.Target == FilterTarget.Tag;
            uploader |= rule.Target == FilterTarget.Uploader;
        }
        if (!tags && !uploader && !japanese) return 0;

        var missing = page.Items.Where(g => (tags && g.Tags.Count == 0) || (uploader && g.Uploader.Length == 0) ||
            (japanese && g.JapaneseTitle.Length == 0)).ToArray();
        int remaining = missing.Length;
        foreach (var batch in missing.Chunk(25))
        {
            token.ThrowIfCancellationRequested();
            var ids = new JsonArray();
            var pending = new Dictionary<long, EhGallerySummary>();
            foreach (var item in batch)
            {
                if (!pending.TryAdd(item.Gid, item)) continue;
                JsonNode pair = new JsonArray(item.Gid, item.Token);
                ids.Add(pair);
            }
            var payload = new JsonObject { ["method"] = "gdata", ["namespace"] = 1, ["gidlist"] = ids };
            EhSite site = batch[0].Site ?? Site;
            try
            {
                string body = await PostJsonAsync(EhUrls.Api(site), payload.ToJsonString(), EhUrls.Home(site), token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("gmetadata", out var rows) || rows.ValueKind != JsonValueKind.Array) break;
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("gid", out var id) ||
                        id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out long gid) ||
                        !pending.Remove(gid, out var item)) continue;
                    if (row.TryGetProperty("title_jpn", out var title) && title.ValueKind == JsonValueKind.String)
                        item.JapaneseTitle = System.Net.WebUtility.HtmlDecode(title.GetString()) ?? "";
                    if (item.Tags.Count == 0 && row.TryGetProperty("tags", out var list) && list.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in list.EnumerateArray())
                            if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } tag) item.Tags.Add(tag);
                    }
                    if (uploader && item.Uploader.Length == 0 && row.TryGetProperty("uploader", out var name) &&
                        name.ValueKind == JsonValueKind.String) item.Uploader = name.GetString() ?? "";
                    if ((!tags || item.Tags.Count > 0) && (!uploader || item.Uploader.Length > 0)) remaining--;
                }
            }
            catch (Exception ex) when (ex is EhException or JsonException or HttpRequestException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                // 补全失败应保留列表。避免对同一个错误连续发出余下批次。
                break;
            }
        }
        return remaining;
    }
}
