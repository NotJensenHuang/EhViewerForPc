using System.Globalization;

namespace EhViewerForPc.Core.Online;

public sealed record AccountOverview(EhImageLimits? Limits, long? ResetGp, string Funds, string Event, bool CanReset);
public sealed record ForumProfile(string Name, string Avatar);

public sealed partial class EhClient
{
    public async Task<AccountOverview> GetAccountOverviewAsync(CancellationToken token)
    {
        if (!IsSignedIn) throw new EhException("请先登录");
        var html = await GetStringAsync(EhUrls.HomePage(EhSite.EHentai), EhUrls.Home(EhSite.EHentai), token).ConfigureAwait(false);
        return EhParser.ParseOverview(html);
    }

    public async Task<AccountOverview> ResetQuotaAsync(string member, long expectedCost, CancellationToken token)
    {
        // 确认与提交之间账号或价格可能已变化。只重读价格，不自动重发扣费请求。
        var current = await GetAccountOverviewAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (member.Length == 0 || Session.UserName != member || !current.CanReset || current.ResetGp != expectedCost)
            throw new EhException("账号或费用已变化，请重新刷新确认");
        string url = EhUrls.HomePage(EhSite.EHentai);
        var html = await PostFormAsync(url, new Dictionary<string, string> { ["reset_imagelimit"] = "Reset Limit" },
            url, token).ConfigureAwait(false);
        return EhParser.ParseOverview(html);
    }

    public async Task<ForumProfile> GetProfileAsync(CancellationToken token)
    {
        if (!long.TryParse(Session.UserName, out long id) || id < 1) throw new EhException("账号标识无效");
        string url = EhUrls.ForumsBase + "/index.php?showuser=" + id;
        var html = await GetStringAsync(url, EhUrls.ForumsBase + "/", token).ConfigureAwait(false);
        return EhParser.ParseForumProfile(html);
    }

    public async Task<string[]> GetSitePreferencesAsync(CancellationToken token)
    {
        var site = Site;
        string html = await GetStringAsync(EhUrls.Base(site) + "/uconfig.php", EhUrls.Home(site), token).ConfigureAwait(false);
        return EhParser.ReadSelectedOptions(html);
    }
}

public static partial class EhParser
{
    public static string[] ReadSelectedOptions(string html)
    {
        var root = HtmlLite.Parse(html);
        var values = new List<string>();
        foreach (var field in root.Descendants("select"))
        {
            if (field.GetAttribute("name") is not { Length: > 0 } name) continue;
            var current = field.Descendants("option").FirstOrDefault(o => o.HasAttribute("selected"));
            if (current != null) values.Add(name + " · " + Clean(current.InnerText));
        }
        foreach (var input in root.Descendants("input"))
        {
            if (!input.HasAttribute("checked") || input.GetAttribute("type") is not ("checkbox" or "radio")) continue;
            string id = input.Id;
            var label = input.AncestorOrSelf(n => n.Name == "label") ??
                (id.Length == 0 ? null : root.Descendants("label").FirstOrDefault(l => l.GetAttribute("for") == id));
            if (label != null) values.Add(input.GetAttribute("name") + " · " + Clean(label.InnerText));
        }
        return values.Distinct().ToArray();
    }

    public static ForumProfile ParseForumProfile(string html)
    {
        var root = HtmlLite.Parse(html);
        var profile = root.FirstDescendantById("profilename");
        var name = profile?.Children.FirstOrDefault(c => c.IsElement)?.InnerText ??
            root.FirstDescendantById("userlinks")?.Descendants("a").FirstOrDefault(a =>
                a.GetAttribute("href").Contains("showuser=", StringComparison.OrdinalIgnoreCase))?.InnerText ?? "";
        if (string.IsNullOrWhiteSpace(name)) throw new EhException("未识别论坛资料");
        string avatar = "";
        if (profile?.Parent is { } parent)
        {
            var image = parent.Children.SkipWhile(n => n != profile).Where(n => n.IsElement)
                .Skip(2).FirstOrDefault()?.FirstDescendant("img");
            if (image != null && Uri.TryCreate(new Uri(EhUrls.ForumsBase), image.GetAttribute("src"), out var uri) &&
                uri is { Scheme: "https", Host: "forums.e-hentai.org", IsDefaultPort: true, UserInfo.Length: 0 })
                avatar = uri.AbsoluteUri;
        }
        return new(Clean(name), avatar);
    }

    public static AccountOverview ParseOverview(string html)
    {
        var root = HtmlLite.Parse(html);
        var limits = TryParseImageLimits(html, out var value) ? value : null;
        long? cost = null;
        string funds = "";
        foreach (var line in root.Descendants("p"))
        {
            string text = Clean(line.InnerText);
            if (text.Contains(" GP", StringComparison.OrdinalIgnoreCase) && text.Contains(" Credits", StringComparison.OrdinalIgnoreCase))
                funds = Clean(text.Replace("[?]", ""));
            if (!text.Contains(" GP", StringComparison.OrdinalIgnoreCase) ||
                !(text.StartsWith("Reset Cost", StringComparison.OrdinalIgnoreCase) ||
                  text.StartsWith("You can reset your image quota", StringComparison.OrdinalIgnoreCase))) continue;
            if (long.TryParse(line.FirstDescendant("strong")?.InnerText, NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture, out long price) && price >= 0) cost = price;
        }
        bool canReset = limits is { IsUnrestricted: false, Used: > 0 } && cost.HasValue &&
            root.Descendants("input").Any(n => n.GetAttribute("name") == "reset_imagelimit" &&
                n.GetAttribute("value") == "Reset Limit" && !n.HasAttribute("disabled"));
        return new(limits, cost, funds, Clean(root.FirstDescendantById("eventpane")?.InnerText ?? ""), canReset);
    }
}
