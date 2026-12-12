using System.Globalization;
using System.Net;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed partial class OnlineGalleryViewModel
{
    internal void OpenCommentLink(Uri link)
    {
        if (_disposed || !link.IsAbsoluteUri || link.Scheme is not ("http" or "https") || link.UserInfo.Length != 0) return;
        if (!OnlineLinkNavigation.TryOpen(_host, link, _details)) _host.OpenExternal(link.AbsoluteUri);
    }
}

internal static class OnlineLinkNavigation
{
    public static bool TryOpen(IOnlineHost host, Uri link, EhGalleryDetails? current = null)
    {
        if (link.Scheme is not ("http" or "https") || link.UserInfo.Length != 0 || !link.IsDefaultPort) return false;
        if (link.Host is "e-hentai.org" or "exhentai.org" or "lofi.e-hentai.org")
        {
            var site = link.Host == "exhentai.org" ? EhSite.ExHentai : EhSite.EHentai;
            string[] path = link.AbsolutePath.Trim('/').Split('/');
            if (EhUrls.TryParseGalleryUrl(link.AbsoluteUri, out _, out long gid, out string token))
            {
                host.OpenGallery(new() { Site = site, Gid = gid, Token = token, Title = $"#{gid}" });
                return true;
            }
            if (path is ["mpv", _, _] && EhUrls.TryParseGalleryUrl(
                $"{EhUrls.Base(site)}/g/{path[1]}/{path[2]}/", out _, out gid, out token))
            {
                int? requested = int.TryParse(link.Fragment.TrimStart('#', 'p'), NumberStyles.None, CultureInfo.InvariantCulture,
                    out int page) && page > 0 ? page : null;
                host.ReadOnline(new() { Site = site, Gid = gid, Token = token }, requested);
                return true;
            }
            if (path is ["s", _, _] && EhUrls.TryParseImageHref(link.AbsolutePath, out var hash, out gid, out int number) &&
                hash.All(char.IsAsciiLetterOrDigit))
            {
                string? known = current?.Gid == gid && current.Site == site ? current.Token : null;
                host.ReadOnline(new() { Site = site, Gid = gid, Token = known ?? "" }, number, known == null ? hash : null);
                return true;
            }
            if (LinkedSearch(link, path) is { } request)
            {
                host.SearchOnline(site, request);
                return true;
            }
        }
        return false;
    }

    private static EhSearchRequest? LinkedSearch(Uri link, string[] path)
    {
        if (path is ["tag" or "uploader", { Length: > 0 } value])
            return new() { Mode = path[0] == "tag" ? EhSearchMode.Tag : EhSearchMode.Uploader,
                Query = WebUtility.UrlDecode(value), AdvancedEnabled = false };
        if (link.AbsolutePath is not ("/" or "/watched" or "/popular")) return null;
        var request = new EhSearchRequest
        {
            AdvancedEnabled = false,
            Mode = link.AbsolutePath switch
            {
                "/watched" => EhSearchMode.Subscription,
                "/popular" => EhSearchMode.Popular,
                _ => EhSearchMode.Normal,
            },
        };
        // 不能等价表达的高级参数交给浏览器，避免静默改变筛选范围。
        foreach (string field in link.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (field.StartsWith("f_search=", StringComparison.Ordinal)) request.Query = WebUtility.UrlDecode(field[9..]);
            else if (field.StartsWith("f_cats=", StringComparison.Ordinal) && int.TryParse(field.AsSpan(7), out int excluded))
                request.CategoryMask = EhCategories.All & ~excluded;
            else return null;
        }
        return request;
    }
}
