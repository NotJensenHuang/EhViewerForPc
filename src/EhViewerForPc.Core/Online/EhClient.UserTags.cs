using System.Globalization;

namespace EhViewerForPc.Core.Online;

public sealed record EhUserTag(long Id, string Term, bool Watched, bool Hidden, int Weight, bool CanRemove);

public static partial class EhParser
{
    public static IReadOnlyList<EhUserTag> ParseUserTags(string html)
    {
        HtmlNode document = HtmlLite.Parse(html);
        var form = document.FirstDescendantById("usertag_form");
        var outer = form?.FirstDescendantById("usertags_outer");
        if (form == null || outer == null)
            throw new EhException(DetectMessage(html) ?? "无法读取站点标签列表，请检查登录状态");

        bool permitsRemoval = form.FirstDescendantById("usertag_target")?.Descendants("option")
            .Any(item => item.GetAttribute("value") == "0") == true;
        var tags = new List<EhUserTag>();
        var ids = new HashSet<long>();
        foreach (var row in outer.Children)
        {
            if (row.IsText || row.Id == "usertag_0") continue;
            if (!row.Id.StartsWith("usertag_", StringComparison.Ordinal) ||
                !long.TryParse(row.Id.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                id <= 0 || !ids.Add(id))
                throw new EhException("站点标签行格式异常，请在网页中核实");

            string key = row.Id[8..];
            string term = row.FirstDescendantById("tagpreview_" + key)?.GetAttribute("title").Trim() ?? "";
            var watch = row.FirstDescendantById("tagwatch_" + key);
            var hide = row.FirstDescendantById("taghide_" + key);
            if (term.Length == 0 || watch == null || hide == null)
                throw new EhException("站点标签缺少名称或状态");
            int.TryParse(row.FirstDescendantById("tagweight_" + key)?.GetAttribute("value"),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int weight);
            bool canRemove = permitsRemoval && row.Descendants("input").Any(i =>
                i.GetAttribute("name") == "modify_usertags[]" && i.GetAttribute("value") == key && !i.HasAttribute("disabled"));
            tags.Add(new(id, term, watch.HasAttribute("checked"), hide.HasAttribute("checked"), weight, canRemove));
        }
        // 不把登录页、截断的表单或结构变更当作空列表，更不能据此推断删除成功。
        if (outer.FirstDescendantById("tagname_new") == null || form.FirstDescendantById("usertag_target") == null)
            throw new EhException("站点标签表单不完整");
        return tags;
    }
}

public sealed partial class EhClient
{
    public async Task<IReadOnlyList<EhUserTag>> GetUserTagsAsync(EhSite site, CancellationToken token)
    {
        if (!IsSignedIn) throw new EhException("请先登录", requiresSignIn: true);
        string html = await GetStringAsync(EhUrls.MyTags(site), EhUrls.Home(site), token).ConfigureAwait(false);
        return EhParser.ParseUserTags(html);
    }

    public Task<IReadOnlyList<EhUserTag>> AddUserTagAsync(EhSite site, string term, bool hide, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(term)) throw new ArgumentException(nameof(term));
        return SubmitUserTagsAsync(site, new()
        {
            ["usertag_action"] = "add",
            ["tagname_new"] = term.Trim(),
            [hide ? "taghide_new" : "tagwatch_new"] = "on",
            ["tagcolor_new"] = "",
            ["tagweight_new"] = "10",
            ["usertag_target"] = "0",
        }, token);
    }

    public Task<IReadOnlyList<EhUserTag>> RemoveUserTagAsync(EhSite site, EhUserTag tag, CancellationToken token)
    {
        if (!tag.CanRemove || tag.Id <= 0) throw new ArgumentException(nameof(tag));
        return SubmitUserTagsAsync(site, new()
        {
            ["usertag_action"] = "mass",
            ["tagname_new"] = "",
            ["tagcolor_new"] = "",
            ["tagweight_new"] = tag.Weight.ToString(CultureInfo.InvariantCulture),
            ["modify_usertags[]"] = tag.Id.ToString(CultureInfo.InvariantCulture),
            ["usertag_target"] = "0",
        }, token);
    }

    private async Task<IReadOnlyList<EhUserTag>> SubmitUserTagsAsync(EhSite site, Dictionary<string, string> fields, CancellationToken token)
    {
        if (!IsSignedIn) throw new EhException("请先登录", requiresSignIn: true);
        string url = EhUrls.MyTags(site);
        string html = await PostFormAsync(url, fields, url, token).ConfigureAwait(false);
        return EhParser.ParseUserTags(html);
    }
}
