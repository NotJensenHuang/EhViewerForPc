using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EhViewerForPc.Core.Online;

public static partial class EhParser
{
    [GeneratedRegex("""https?://[^\s<>"'，。；！？、【】「」]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainLinkRegex();

    private static List<EhCommentPart> ParseCommentBody(HtmlNode body, EhGalleryDetails details)
    {
        var parts = new List<EhCommentPart>();
        var origin = new Uri(EhUrls.Detail(details.Site ?? EhSite.EHentai, details.Gid, details.Token));
        Visit(body, null, CommentStyle.None, false, 0);
        return parts;

        void Visit(HtmlNode node, Uri? link, CommentStyle style, bool insideAnchor, int depth)
        {
            if (depth > 64) return;
            if (node.IsText)
            {
                string text = node.Text ?? "";
                int start = 0;
                // 即使 href 无效，也不能把伪装成网址的锚文本自动改成另一个链接。
                if (!insideAnchor)
                {
                    foreach (Match match in PlainLinkRegex().Matches(text))
                    {
                        string url = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ']', '}', '）');
                        if (url.EndsWith(')') && !url.Contains('(')) url = url.TrimEnd(')');
                        if (WebLink(origin, url) is not { } target) continue;
                        if (start < match.Index) parts.Add(new(text[start..match.Index], null, style));
                        parts.Add(new(url, target, style));
                        start = match.Index + url.Length;
                    }
                }
                if (start < text.Length) parts.Add(new(text[start..], link, style));
                return;
            }

            string name = node.Name.ToLowerInvariant();
            switch (name)
            {
                case "script": case "style": return;
                case "br": parts.Add(new("\n")); return;
                case "a":
                    insideAnchor = true;
                    link = WebLink(origin, node.GetAttribute("href"));
                    break;
                case "img":
                    // 不因查看评论自动请求第三方图片。保留图片外层链接和替代文本。
                    var source = WebLink(origin, node.GetAttribute("src"));
                    link ??= source;
                    string alt = node.GetAttribute("alt");
                    parts.Add(new(alt.Length > 0 ? alt : link?.AbsoluteUri ?? "▧", link, style, source));
                    return;
                case "strong": case "b": style |= CommentStyle.Bold; break;
                case "em": case "i": style |= CommentStyle.Italic; break;
                case "u": style |= CommentStyle.Underline; break;
                case "strike": case "s": case "del": style |= CommentStyle.Strike; break;
            }
            bool block = depth > 0 && name is "p" or "div" or "blockquote" or "li";
            if (block && parts.Count > 0 && !parts[^1].Text.EndsWith('\n')) parts.Add(new("\n"));
            int before = parts.Count;
            foreach (HtmlNode child in node.Children) Visit(child, link, style, insideAnchor, depth + 1);
            if (name == "a" && link != null && parts.Count == before) parts.Add(new(link.AbsoluteUri, link, style));
            if (block && parts.Count > before && !parts[^1].Text.EndsWith('\n')) parts.Add(new("\n"));
        }
    }

    internal static Uri? WebLink(Uri origin, string raw)
    {
        string url = raw.Trim();
        if (url.Length is 0 or > 8192 || url.Contains('\\') || url.Any(char.IsControl) ||
            !Uri.TryCreate(origin, url, out Uri? uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length > 0 || uri.Host.Length == 0) return null;
        return uri;
    }

    public static string ParseEditableComment(string json, long expectedId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!MatchesComment(root, expectedId) ||
                !root.TryGetProperty("editable_comment", out JsonElement html) || html.ValueKind != JsonValueKind.String)
                throw new EhException("站点未返回对应评论的原文");

            // HtmlLite 对 textarea 保留原始实体。只解码一次，保留 BBCode、空白和换行。
            HtmlNode? field = HtmlLite.Parse(html.GetString()).Descendants("textarea")
                .FirstOrDefault(n => n.GetAttribute("name") == "commenttext_edit");
            string? source = WebUtility.HtmlDecode(field?.RawText);
            return !string.IsNullOrWhiteSpace(source) ? source : throw new EhException("未能读取评论原文");
        }
        catch (JsonException ex) { throw new EhException("站点返回的评论原文无法解析", inner: ex); }
    }

    private static bool MatchesComment(JsonElement root, long id) =>
        root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("error", out _) &&
        root.TryGetProperty("comment_id", out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out long actual) && actual == id && id > 0;

    public static EhCommentActionResult ParseCommentVote(string json, long expectedId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
                return new() { Message = error.ToString() };
            if (MatchesComment(root, expectedId) &&
                root.TryGetProperty("comment_vote", out var v) && v.ValueKind == JsonValueKind.Number &&
                v.TryGetInt32(out int vote) && vote is >= -1 and <= 1 &&
                root.TryGetProperty("comment_score", out var s) && s.ValueKind == JsonValueKind.Number &&
                s.TryGetInt32(out int score))
                return new() { Success = true, Score = score, Vote = vote, Message = vote == 0 ? "已撤票" : "投票已记录" };
        }
        catch (JsonException) { }
        return new() { Message = "无法确认投票结果，请刷新评论" };
    }
}
