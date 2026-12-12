using System.Globalization;
using System.Text;

namespace EhViewerForPc.Core.Online;

/// <summary>URL builders for every E-Hentai page the client talks to.</summary>
public static class EhUrls
{
    public const string EHentaiBase = "https://e-hentai.org";
    public const string ExHentaiBase = "https://exhentai.org";
    public const string ForumsBase = "https://forums.e-hentai.org";

    public static string Base(EhSite site) => site == EhSite.ExHentai ? ExHentaiBase : EHentaiBase;

    public static string SiteName(EhSite site) => site == EhSite.ExHentai ? "ExHentai" : "E-Hentai";

    public static string Login => ForumsBase + "/index.php?act=Login&CODE=01";

    public static string Home(EhSite site) => Base(site) + "/";
    public static string MyTags(EhSite site) => Base(site) + "/mytags";

    /// <summary>Account home page; carries the current Image Limits reading.</summary>
    public static string HomePage(EhSite site) => Base(site) + "/home.php";

    public static string AdjustThumbnail(string url, int size, bool fixHost)
    {
        if ((!fixHost && size is not (250 or 300)) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.UserInfo.Length > 0 || !uri.IsDefaultPort ||
            !(uri.Host is "ehgt.org" or "exhentai.org" or "e-hentai.org" or "s.exhentai.org" ||
              uri.Host.EndsWith(".ehgt.org", StringComparison.Ordinal))) return url;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[^3].Length != 2 || parts[^2].Length != 2 ||
            !parts[^1].StartsWith(parts[^3] + parts[^2], StringComparison.OrdinalIgnoreCase)) return url;
        string file = parts[^1];
        int dot = file.LastIndexOf('.');
        int underscore = file.LastIndexOf('_');
        if (size is 250 or 300 && underscore > 0 && dot > underscore + 1 &&
            int.TryParse(file.AsSpan(underscore + 1, dot - underscore - 1), out _))
            file = file[..(underscore + 1)] + size + file[dot..];
        if (fixHost) return $"https://ehgt.org/{parts[^3]}/{parts[^2]}/{file}";
        if (file == parts[^1]) return url;
        return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath[..^parts[^1].Length] + file + uri.Query;
    }

    public static string Popular(EhSite site, int page) =>
        Base(site) + "/popular" + (page > 0 ? "?page=" + page : string.Empty);

    public static string Watched(EhSite site, int page) =>
        Base(site) + "/watched" + (page > 0 ? "?page=" + page : string.Empty);

    public static string History(EhSite site, int page) =>
        Base(site) + "/history.php" + (page > 0 ? "?page=" + page : string.Empty);

    public static string Toplist(EhSite site, int toplistIndex, int page)
    {
        // Android also always uses the public site's leaderboard endpoint.
        var builder = new StringBuilder(EHentaiBase);
        builder.Append("/toplist.php?tl=").Append(toplistIndex);
        if (page > 0) builder.Append("&p=").Append(page);
        return builder.ToString();
    }

    public static string Search(EhSite site, EhSearchRequest request, int page)
    {
        if (request.Mode == EhSearchMode.Popular) return Popular(site, page);
        if (request.Mode == EhSearchMode.Toplist) return Toplist(site, request.ToplistIndex, page);
        if (request.Mode is EhSearchMode.Uploader or EhSearchMode.Tag)
            return Base(site) + (request.Mode == EhSearchMode.Uploader ? "/uploader/" : "/tag/") +
                Uri.EscapeDataString(request.EffectiveQuery) + (page > 0 ? "/" + page : string.Empty);
        var builder = new StringBuilder(Base(site));
        builder.Append(request.Mode == EhSearchMode.Subscription ? "/watched?f_search=" : "/?f_search=")
            .Append(Uri.EscapeDataString(request.EffectiveQuery));

        // f_cats is the mask of categories to *exclude*.
        int exclude = EhCategories.All & ~request.CategoryMask;
        if (exclude != 0) builder.Append("&f_cats=").Append(exclude);

        if (request.AdvancedEnabled && request.Mode != EhSearchMode.Filter)
        {
            builder.Append("&advsearch=1");
            if (request.SearchName) builder.Append("&f_sname=on");
            if (request.SearchTags) builder.Append("&f_stags=on");
            if (request.SearchDescription) builder.Append("&f_sdesc=on");
            if (request.SearchTorrentNames) builder.Append("&f_storr=on");
            if (request.OnlyTorrents) builder.Append("&f_sto=on");
            if (request.OnlyExpunged) builder.Append("&f_sh=on");
            if (request.SearchLowPowerTags) builder.Append("&f_sdt1=on");
            if (request.SearchDownvotedTags) builder.Append("&f_sdt2=on");
            if (request.DisableLanguageFilter) builder.Append("&f_sfl=on");
            if (request.DisableUploaderFilter) builder.Append("&f_sfu=on");
            if (request.DisableTagFilter) builder.Append("&f_sft=on");
            if (request.MinRating > 0) builder.Append("&f_sr=on&f_srdd=").Append(Math.Clamp(request.MinRating, 2, 5));
            if (request.MinPages > 0 || request.MaxPages > 0)
            {
                builder.Append("&f_sp=on&f_spf=");
                if (request.MinPages > 0) builder.Append(request.MinPages);
                builder.Append("&f_spt=");
                if (request.MaxPages > 0) builder.Append(request.MaxPages);
            }
        }

        if (page > 0) builder.Append("&page=").Append(page);
        return builder.ToString();
    }

    /// <summary>Gets the site's image upload search endpoint.</summary>
    public static string ImageSearch(EhSite site) => site == EhSite.ExHentai
        ? "https://upld.exhentai.org/upld/image_lookup.php"
        : "https://upld.e-hentai.org/image_lookup.php";

    public static string Favorites(EhSite site, int slot, EhSearchRequest? request, int page,
        string? order = null, DateOnly? seek = null)
    {
        var builder = new StringBuilder(Base(site)).Append("/favorites.php");
        char separator = '?';
        void Append(string key, string value)
        {
            builder.Append(separator).Append(key).Append('=').Append(value);
            separator = '&';
        }
        if (slot is >= 0 and <= 9) Append("favcat", slot.ToString());
        if (order is "f" or "p") Append("inline_set", "fs_" + order);
        if (seek.HasValue) Append("seek", seek.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        else if (page > 0) Append("page", page.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (request is not null && request.Query.Trim().Length > 0)
        {
            Append("f_search", Uri.EscapeDataString(request.Query.Trim()));
            builder.Append("&sn=on&st=on&sf=on");
        }

        return builder.ToString();
    }

    public static string Detail(EhSite site, long gid, string token) =>
        $"{Base(site)}/g/{gid}/{token}/";

    public static string PageList(EhSite site, long gid, string token, int pageIndex) =>
        pageIndex <= 0
            ? $"{Base(site)}/g/{gid}/{token}/"
            : $"{Base(site)}/g/{gid}/{token}/?p={pageIndex}";

    public static string ImagePage(EhSite site, EhPageRef page) =>
        $"{Base(site)}/s/{page.Hash}/{page.Gid}-{page.Page}";

    public static string GalleryPopup(EhSite site, long gid, string token, string action) =>
        $"{Base(site)}/gallerypopups.php?gid={gid}&t={token}&act={action}";

    public static string Torrents(EhSite site, long gid, string token) =>
        $"{Base(site)}/gallerytorrents.php?gid={gid}&t={token}";

    public static string Archiver(EhSite site, long gid, string token) =>
        $"{Base(site)}/archiver.php?gid={gid}&token={token}";

    /// <summary>表单带有 or 令牌时才回传，不能用画质键代替令牌。</summary>
    public static string ArchiveRequest(EhSite site, long gid, string token, string or) =>
        Archiver(site, gid, token) + (or.Length == 0 ? "" : "&or=" + Uri.EscapeDataString(or));

    /// <summary>The site's H@H client management page.</summary>
    public static string HathClient(EhSite site) => Base(site) + "/hathdler.php";

    public static string Api(EhSite site) => Base(site) + "/api.php";

    /// <summary>Absolute URL for a possibly protocol-relative or relative href.</summary>
    public static string Absolute(EhSite site, string href)
    {
        if (string.IsNullOrWhiteSpace(href)) return string.Empty;
        if (href.StartsWith("//", StringComparison.Ordinal)) return "https:" + href;
        if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return href;
        if (href.StartsWith('/')) return Base(site) + href;
        return Base(site) + "/" + href;
    }

    public static string HostOf(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return uri.Host;
        return string.Empty;
    }

    /// <summary>解析搜索框中的画廊链接，并保留链接指定的站点。</summary>
    public static bool TryParseGalleryUrl(string input, out EhSite site, out long gid, out string token)
    {
        site = default;
        gid = 0;
        token = string.Empty;

        string url = input.Trim();
        if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
        if (url.StartsWith("e-hentai.org/", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("exhentai.org/", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Host is not ("e-hentai.org" or "exhentai.org" or "lofi.e-hentai.org")) return false;

        ReadOnlySpan<char> path = uri.AbsolutePath.AsSpan();
        if (!path.StartsWith("/g/", StringComparison.OrdinalIgnoreCase)) return false;
        path = path[3..];
        if (path.EndsWith("/")) path = path[..^1];
        int slash = path.IndexOf('/');
        if (slash <= 0 || slash == path.Length - 1 ||
            !long.TryParse(path[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0) return false;

        ReadOnlySpan<char> galleryToken = path[(slash + 1)..];
        foreach (char c in galleryToken)
        {
            if (!char.IsAsciiLetterOrDigit(c)) return false;
        }

        site = uri.Host == "exhentai.org" ? EhSite.ExHentai : EhSite.EHentai;
        gid = id;
        token = galleryToken.ToString();
        return true;
    }

    /// <summary>Returns (gid, token) when the href addresses a gallery page.</summary>
    public static bool TryParseGalleryHref(string href, out long gid, out string token)
    {
        gid = 0;
        token = string.Empty;
        if (string.IsNullOrEmpty(href)) return false;

        int marker = href.IndexOf("/g/", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return false;

        ReadOnlySpan<char> rest = href.AsSpan(marker + 3);
        int slash = rest.IndexOf('/');
        if (slash <= 0) return false;

        if (!long.TryParse(rest[..slash], out gid)) return false;
        ReadOnlySpan<char> tail = rest[(slash + 1)..];
        int end = tail.IndexOfAny('/', '?', '#');
        if (end < 0) end = tail.Length;
        token = tail[..end].ToString();
        return token.Length > 0 && gid > 0;
    }

    /// <summary>Returns the page hash/page number when the href addresses an image viewer.</summary>
    public static bool TryParseImageHref(string href, out string hash, out long gid, out int page)
    {
        hash = string.Empty;
        gid = 0;
        page = 0;
        if (string.IsNullOrEmpty(href)) return false;

        int marker = href.IndexOf("/s/", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return false;

        ReadOnlySpan<char> rest = href.AsSpan(marker + 3);
        int slash = rest.IndexOf('/');
        if (slash <= 0) return false;
        hash = rest[..slash].ToString();

        ReadOnlySpan<char> tail = rest[(slash + 1)..];
        int end = tail.IndexOfAny('/', '?', '#');
        if (end < 0) end = tail.Length;
        tail = tail[..end];

        // Viewer URLs are /s/{hash}/{gid}-{page} (gid first).
        int dash = tail.IndexOf('-');
        if (dash <= 0) return false;
        return long.TryParse(tail[..dash], out gid) &&
               int.TryParse(tail[(dash + 1)..], out page) &&
               gid > 0 && page > 0;
    }
}
