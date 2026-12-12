using System.Globalization;
using System.Text.RegularExpressions;

namespace EhViewerForPc.Core.Online;

/// <summary>
/// HTML → model translation for the pages the client scrapes.
///
/// The live markup is not the classic layout documented by older clients:
/// detail fields live in <c>#gdd</c> label/value rows, tags are a
/// <c>#taglist</c> table whose first cell holds the namespace, preview
/// thumbnails are CSS sprite slices (<c>div[title][style]</c>) rather than
/// <c>img</c> tags, and the full-size image is reached through the
/// <c>nl('keystamp')</c> hook. Every field therefore has a fallback and a
/// missing value never fails a request.
/// </summary>
public static partial class EhParser
{
    [GeneratedRegex("""(?:^|;)\s*background(?:-image)?\s*:[^;]*?\burl\(\s*(?:"(?<url>[^"]+)"|'(?<url>[^']+)'|(?<url>[^\s'")]+))\s*\)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CoverBackgroundRegex();

    [GeneratedRegex(@"(\d+)\s*pages?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PagesRegex();

    [GeneratedRegex(@"(\d{4}-\d{2}-\d{2})\s*(\d{2}:\d{2})?", RegexOptions.CultureInvariant)]
    private static partial Regex PostedRegex();

    [GeneratedRegex(@"(?:Average|Rating):\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RatingRegex();

    [GeneratedRegex(@"background-position\s*:\s*(-?\d+)(?:px)?\s+(-?\d+)(?:px)?\s*(?:;|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListRatingPositionRegex();

    [GeneratedRegex(@"[?&]p=(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex PageParamRegex();

    [GeneratedRegex(@"(?:(\d[\d,]*)\s*-\s*(\d[\d,]*)\s+)?of\s+([0-9,]+)\s+images", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TotalImagesRegex();

    [GeneratedRegex(@"width\s*:\s*(\d+)px;\s*height\s*:\s*(\d+)px", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThumbBoxRegex();

    [GeneratedRegex(@"nl\('([^']+)'\)", RegexOptions.CultureInvariant)]
    private static partial Regex NlKeyRegex();

    [GeneratedRegex(@"([0-9][0-9,]*)\s*(?:/|towards (?:your account |a )limit of)\s*([0-9][0-9,]*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ImageLimitPairRegex();

    [GeneratedRegex(@"<option[^>]*value\s*=\s*""(?<slot>[0-9]+)""[^>]*selected", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SelectedFavSlotRegex();

    [GeneratedRegex(@"var\s+apiuid\s*=\s*(-?[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ApiUidRegex();

    [GeneratedRegex(@"var\s+apikey\s*=\s*""([^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyRegex();

    [GeneratedRegex(@"\bTorrent Download\s*\(\s*([0-9]+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TorrentCountRegex();

    [GeneratedRegex(@"Posted on\s+(.+?)\s+by:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommentPostedRegex();

    [GeneratedRegex(@"([+-]?[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex SignedNumberRegex();

    [GeneratedRegex(@"[?&]or=([^&""]*)", RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveOrRegex();

    [GeneratedRegex("""\bdo_hathdl\(\s*['"]([a-z0-9]+)['"]\s*\)""", RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveKeyRegex();

    [GeneratedRegex(@"(?:^|;)\s*background-color\s*:\s*rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*[,)]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CloudFavoriteColorRegex();

    private static bool HasCloudFavorite(HtmlNode scope, long gid)
    {
        string? style = scope.FirstDescendantById("posted_" + gid)?.GetAttribute("style");
        if (string.IsNullOrEmpty(style)) return false;
        Match match = CloudFavoriteColorRegex().Match(style);
        return match.Success && (match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value) is
            ("0","0","0") or ("240","0","0") or ("240","160","0") or ("208","208","0") or ("0","128","0") or
            ("144","240","64") or ("64","176","240") or ("0","0","240") or ("80","0","128") or ("224","128","224");
    }

    [GeneratedRegex(@"You must have a H@H client assigned to your account to use this feature\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HathClientRequiredRegex();

    // ------------------------------------------------------------- listings

    public static EhGalleryListPage ParseGalleryList(string html, EhSite site, int pageIndex)
    {
        var page = new EhGalleryListPage { PageIndex = pageIndex };
        HtmlNode document = HtmlLite.Parse(html);
        page.SiteEvent = Clean(document.FirstDescendantById("eventpane")?.InnerText);
        if (html.Contains("favcat=", StringComparison.OrdinalIgnoreCase)) ParseFavoriteGroups(document, page);

        var seen = new HashSet<long>();
        foreach (HtmlNode anchor in document.Descendants("a"))
        {
            if (!EhUrls.TryParseGalleryHref(anchor.GetAttribute("href"), out long gid, out string token)) continue;
            if (!seen.Add(gid)) continue;

            HtmlNode? container =
                anchor.AncestorOrSelf(n => string.Equals(n.Name, "tr", StringComparison.OrdinalIgnoreCase)) ??
                anchor.AncestorOrSelf(n => n.HasClass("gl1e") || n.HasClass("gl2c") || n.HasClass("gl1c"));

            HtmlNode scope = container ?? anchor.Parent ?? anchor;
            var summary = new EhGallerySummary
            {
                Site = site,
                Gid = gid,
                Token = token,
                Title = ExtractTitle(scope, anchor),
                Category = ExtractCategory(scope),
                ThumbUrl = ExtractThumb(scope),
                Pages = ExtractPages(scope),
                Rating = ExtractListRating(scope),
                Posted = ExtractPosted(scope),
                Uploader = ExtractUploader(scope),
                IsCloudFavorite = HasCloudFavorite(scope, gid),
            };

            EhCategory? category = EhCategories.Parse(summary.Category);
            summary.CategoryKey = category?.ToString() ?? string.Empty;
            summary.CategoryColor = EhCategories.GetColor(category ?? EhCategory.Misc);
            ExtractListTags(scope).ForEach(summary.Tags.Add);
            page.Items.Add(summary);
        }

        HtmlNode? next = document.FirstDescendantById("dnext") ?? document.FirstDescendantById("unext");
        string nextHref = next?.GetAttribute("href") ?? string.Empty;
        if (nextHref.Length == 0)
        {
            foreach (HtmlNode anchor in document.Descendants("a"))
            {
                if (!string.Equals(anchor.GetAttribute("rel"), "next", StringComparison.OrdinalIgnoreCase)) continue;
                nextHref = anchor.GetAttribute("href");
                if (nextHref.Length > 0) break;
            }
        }

        // The gallery list pager exposes a "next" link relative to the site
        // root; the front page uses ?page=N (1-based) while search uses the
        // same parameter, so trusting the site's own href is safest.
        page.NextUrl = EhUrls.Absolute(site, nextHref);
        page.HasMore = page.NextUrl.Length > 0;

        if (page.Items.Count == 0)
        {
            page.StatusMessage = DetectMessage(html) ?? "没有结果";
        }

        return page;
    }

    private static string ExtractTitle(HtmlNode scope, HtmlNode anchor)
    {
        HtmlNode? name = scope.FirstDescendantByClass("glname");
        if (name is not null)
        {
            // The compact layout wraps the title AND the tag chips inside one
            // anchor (<div class="glink">title</div><div class="gt">tag</div>…),
            // so the anchor text must never be used as the title.
            HtmlNode? glink = name.FirstDescendantByClass("glink");
            string text = Clean(glink?.InnerText ?? string.Empty);
            if (text.Length > 0) return text;

            HtmlNode? link = name.FirstDescendant("a");
            HtmlNode? titleOnly = link?.FirstDescendantByClass("glink");
            text = Clean(titleOnly?.InnerText ?? link?.GetAttribute("title") ?? string.Empty);
            if (text.Length > 0) return text;
        }

        foreach (HtmlNode node in scope.DescendantsByClass("glink"))
        {
            if (node.AncestorOrSelf(n => n.HasClass("glcat")) is not null) continue;
            HtmlNode? link = node.FirstDescendant("a");
            string text = Clean(link?.InnerText ?? node.InnerText);
            if (text.Length > 0) return text;
        }

        HtmlNode? titleNode = scope.FirstDescendantByClass("gl4e") ?? scope.FirstDescendantByClass("gl3e");
        if (titleNode is not null)
        {
            HtmlNode? link = titleNode.FirstDescendant("a");
            if (link is not null && link.InnerText.Length > 0) return Clean(link.InnerText);
        }

        // Fallback: the longest anchor text in the row (image anchors are empty).
        string best = anchor.GetAttribute("title");
        foreach (HtmlNode candidate in scope.Descendants("a"))
        {
            if (!EhUrls.TryParseGalleryHref(candidate.GetAttribute("href"), out _, out _)) continue;
            string text = Clean(candidate.InnerText);
            if (text.Length > best.Length) best = text;
        }

        return Clean(best);
    }

    private static string ExtractCategory(HtmlNode scope)
    {
        HtmlNode? cell = scope.FirstDescendantByClass("glcat");
        string text = cell?.InnerText ?? string.Empty;
        return Clean(text);
    }

    private static string ExtractThumb(HtmlNode scope)
    {
        HtmlNode? thumbBox = scope.FirstDescendantByClass("glthumb") ??
                             scope.FirstDescendantByClass("gl2e") ??
                             scope.FirstDescendantByClass("gl1e");
        HtmlNode? image = (thumbBox ?? scope).FirstDescendant("img") ?? scope.FirstDescendant("img");
        if (image is null) return string.Empty;

        string src = image.GetAttribute("data-src");
        if (src.Length == 0) src = image.GetAttribute("src");
        return NormalizeUrl(src);
    }

    private static int ExtractPages(HtmlNode scope)
    {
        Match match = PagesRegex().Match(scope.InnerText);
        return match.Success && int.TryParse(match.Groups[1].Value, out int pages) ? pages : 0;
    }

    private static double ExtractListRating(HtmlNode scope)
    {
        HtmlNode? stars = scope.FirstDescendantByClass("ir");
        if (stars is null) return 0;
        Match position = ListRatingPositionRegex().Match(stars.GetAttribute("style"));
        if (!position.Success ||
            !int.TryParse(position.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
            !int.TryParse(position.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
            x is > 0 or < -80 || x % 16 != 0 || y is not (-1 or -21)) return 0;
        // 列表只提供半星精度；横向每格 16px，第二行的 sprite 表示半星。
        return Math.Clamp(5 + x / 16d - (y == -21 ? .5 : 0), 0, 5);
    }

    private static string ExtractPosted(HtmlNode scope)
    {
        Match match = PostedRegex().Match(scope.InnerText);
        if (!match.Success) return string.Empty;
        return match.Groups[2].Success ? $"{match.Groups[1].Value} {match.Groups[2].Value}" : match.Groups[1].Value;
    }

    private static string ExtractUploader(HtmlNode scope)
    {
        foreach (HtmlNode anchor in scope.Descendants("a"))
        {
            if (!anchor.GetAttribute("href").Contains("uploader", StringComparison.OrdinalIgnoreCase)) continue;
            if (anchor.InnerText.Length > 0) return Clean(anchor.InnerText);
        }

        return string.Empty;
    }

    /// <summary>
    /// Reads the tag chips of a list row. Each chip carries
    /// <c>title="namespace:tag"</c>; the visible text is only the tag name.
    /// </summary>
    private static List<string> ExtractListTags(HtmlNode scope)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (HtmlNode node in scope.Descendants())
        {
            if (!node.HasClass("gt") && !node.HasClass("gtl") && !node.HasClass("gtw")) continue;
            string title = node.GetAttribute("title").Trim();
            string value = title.Length > 0 ? title : Clean(node.InnerText);
            if (value.Length > 0 && seen.Add(value)) tags.Add(value);
        }

        return tags;
    }

    // -------------------------------------------------------------- details

    public static EhGalleryDetails ParseGalleryDetail(string html, EhSite site, long gid, string token)
    {
        HtmlNode document = HtmlLite.Parse(html);
        var details = new EhGalleryDetails
        {
            Site = site,
            Gid = gid,
            Token = token,
            Title = Clean(document.FirstDescendantById("gn")?.InnerText ?? string.Empty),
            JapaneseTitle = Clean(document.FirstDescendantById("gj")?.InnerText ?? string.Empty),
        };

        // Category: #gdc holds one div.cs per category link, without a label.
        HtmlNode? gdc = document.FirstDescendantById("gdc");
        if (gdc is not null)
        {
            foreach (HtmlNode cell in gdc.DescendantsByClass("cs"))
            {
                string text = cell.InnerText;
                if (text.Contains(':')) continue;
                if (text.Length == 0) continue;
                details.Category = Clean(text);
                break;
            }
        }

        // Metadata rows: #gdd > table > tr > td.gdt1 (label) / td.gdt2 (value).
        HtmlNode? gdd = document.FirstDescendantById("gdd");
        if (gdd is not null)
        {
            foreach (HtmlNode row in gdd.Descendants("tr"))
            {
                List<HtmlNode> cells = row.Descendants("td").ToList();
                if (cells.Count < 2) continue;
                string label = Clean(cells[0].InnerText).TrimEnd(':');
                string value = Clean(cells[1].InnerText);
                ApplyDetailField(details, label, value);
                if (label.Equals("Parent", StringComparison.OrdinalIgnoreCase) && cells[1].FirstDescendant("a") is { } parent)
                    details.ParentGallery = RelatedGallery(details, parent);
            }
        }

        if (details.Uploader.Length == 0)
        {
            HtmlNode? gdn = document.FirstDescendantById("gdn");
            HtmlNode? link = gdn?.FirstDescendant("a");
            if (link is not null) details.Uploader = Clean(link.InnerText);
        }

        if (details.Category.Length > 0)
        {
            EhCategory? category = EhCategories.Parse(details.Category);
            details.CategoryKey = category?.ToString() ?? string.Empty;
            details.CategoryColor = EhCategories.GetColor(category ?? EhCategory.Misc);
        }

        HtmlNode? rating = document.FirstDescendantById("rating_label");
        if (rating is not null)
        {
            Match match = RatingRegex().Match(rating.InnerText);
            if (match.Success &&
                double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                details.Rating = value;
            }
        }

        HtmlNode? favoriteCount = document.FirstDescendantById("favcount");
        if (favoriteCount is not null) details.Favorited = Clean(favoriteCount.InnerText);

        HtmlNode? ratingCount = document.FirstDescendantById("rating_count");
        if (ratingCount is not null &&
            int.TryParse(Clean(ratingCount.InnerText).Replace(",", string.Empty), out int votes))
        {
            details.RatingCount = votes;
        }

        ParseApiIdentity(html, details);
        ParseDetailActions(document, site, details);
        ParseComments(document, details);

        HtmlNode? thumb = document.FirstDescendantById("gd1");
        if (thumb is not null) details.ThumbUrl = ParseDetailCover(thumb, site, gid, token);

        HtmlNode? taglist = document.FirstDescendantById("taglist");
        if (taglist is not null) ParseTags(taglist, details);

        if (details.Pages == 0)
        {
            Match match = PagesRegex().Match(document.InnerText);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int pages)) details.Pages = pages;
        }

        // The slot lives on the addfav popup, not on this page; the state comes
        // from #favoritelink. Details parsed here keep FavoriteSlot at -1 and the
        // client fills it in only when it needs to preselect the slot combo.
        ParseFavoriteState(document, details);
        if (document.FirstDescendantById("gnd") is { } versions)
        {
            foreach (HtmlNode anchor in versions.Descendants("a"))
            {
                var version = RelatedGallery(details, anchor);
                if (version != null && !details.NewVersions.Any(v => v.Gid == version.Gid))
                    details.NewVersions.Add(version);
            }
        }
        // 详情已包含第一个预览分组，不再次解析 HTML，也不需要重复请求画廊。
        if (ReadPreviews(document, site, 0, gid, details.Pages) is { Pages.Count: > 0 } first)
        {
            details.FirstPreview = first;
            if (details.Pages == 0) details.Pages = first.TotalPages;
        }
        return details;
    }

    private static EhGallerySummary? RelatedGallery(EhGalleryDetails current, HtmlNode anchor)
    {
        var origin = new Uri(EhUrls.Detail(current.Site ?? EhSite.EHentai, current.Gid, current.Token));
        Uri? link = WebLink(origin, anchor.GetAttribute("href"));
        if (link == null || !EhUrls.TryParseGalleryUrl(link.AbsoluteUri, out var site, out long gid, out string token) ||
            gid == current.Gid) return null;
        string title = Clean(anchor.InnerText);
        return new() { Site = site, Gid = gid, Token = token, Title = title.Length == 0 ? $"#{gid}" : title };
    }

    private static string ParseDetailCover(HtmlNode cover, EhSite site, long gid, string token)
    {
        var galleryUri = new Uri(EhUrls.Detail(site, gid, token));
        foreach (HtmlNode image in cover.Descendants("img"))
        {
            string url = ResolveDetailCoverUrl(galleryUri, image.GetAttribute("data-src"));
            if (url.Length > 0) return url;
            url = ResolveDetailCoverUrl(galleryUri, image.GetAttribute("src"));
            if (url.Length > 0) return url;
        }

        // 详情页也会把封面放在 #gd1 子元素的 CSS 背景中。
        foreach (HtmlNode element in cover.Descendants())
        {
            Match image = CoverBackgroundRegex().Match(element.GetAttribute("style"));
            if (!image.Success) continue;
            string url = ResolveDetailCoverUrl(galleryUri, image.Groups["url"].Value);
            if (url.Length > 0) return url;
        }

        return string.Empty;
    }

    private static string ResolveDetailCoverUrl(Uri galleryUri, string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        Uri.TryCreate(galleryUri, value.Trim(), out Uri? uri) &&
        uri.Scheme is "http" or "https" ? uri.AbsoluteUri : string.Empty;

    private static void ApplyDetailField(EhGalleryDetails details, string label, string value)
    {
        switch (label.Trim().ToLowerInvariant())
        {
            case "posted":
                details.Posted = value;
                break;
            case "parent":
                details.Parent = value;
                break;
            case "visible":
                details.Visible = value;
                break;
            case "language":
                // "English TR" — the translation marker is a separate span.
                details.Language = value.Replace(" TR", string.Empty, StringComparison.Ordinal).Trim();
                break;
            case "file size":
                details.FileSize = value;
                break;
            case "length":
                Match pages = PagesRegex().Match(value);
                if (pages.Success && int.TryParse(pages.Groups[1].Value, out int count)) details.Pages = count;
                break;
        }
    }

    private static void ParseTags(HtmlNode taglist, EhGalleryDetails details)
    {
        foreach (HtmlNode row in taglist.Descendants("tr"))
        {
            List<HtmlNode> cells = row.Descendants("td").ToList();
            if (cells.Count < 2) continue;

            string space = Clean(cells[0].InnerText).TrimEnd(':');
            if (space.Length == 0) continue;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HtmlNode group in cells[1].Descendants())
            {
                if (!group.HasClass("gt") && !group.HasClass("gtl")) continue;
                HtmlNode? anchor = group.FirstDescendant("a");
                string name = Clean(anchor?.InnerText ?? group.InnerText);
                if (name.Length == 0 || !seen.Add(name)) continue;

                details.Tags.Add(new EhTag
                {
                    Namespace = space,
                    Name = name,
                    DisplayName = name,
                });
            }
        }
    }

    /// <summary>
    /// Reads <c>var apiuid/apikey</c> from the detail page. Rating and comment
    /// voting sign their API calls with these values; anonymous pages send -1.
    /// </summary>
    private static void ParseApiIdentity(string html, EhGalleryDetails details)
    {
        Match uid = ApiUidRegex().Match(html);
        if (uid.Success && long.TryParse(uid.Groups[1].Value, out long value)) details.ApiUid = value;

        Match key = ApiKeyRegex().Match(html);
        if (key.Success) details.ApiKey = key.Groups[1].Value;
    }

    /// <summary>
    /// #gd5 carries two popup links: gallerytorrents.php and archiver.php. They
    /// are only rendered for galleries that actually have one, so a missing link
    /// means the action is unavailable rather than a parse failure.
    /// </summary>
    private static void ParseDetailActions(HtmlNode document, EhSite site, EhGalleryDetails details)
    {
        foreach (HtmlNode anchor in document.Descendants("a"))
        {
            string onclick = anchor.GetAttribute("onclick");
            if (!onclick.Contains("popUp", StringComparison.OrdinalIgnoreCase)) continue;

            int start = onclick.IndexOf("popUp('", StringComparison.Ordinal);
            if (start < 0) continue;
            start += "popUp('".Length;
            int end = onclick.IndexOf('\'', start);
            if (end <= start) continue;

            string url = onclick[start..end].Replace("&amp;", "&", StringComparison.Ordinal);
            if (url.Length == 0) continue;

            if (url.Contains("gallerytorrents.php", StringComparison.OrdinalIgnoreCase))
            {
                details.TorrentUrl = EhUrls.Absolute(site, url);
                Match count = TorrentCountRegex().Match(Clean(anchor.InnerText));
                if (count.Success && int.TryParse(count.Groups[1].Value, out int torrents)) details.TorrentCount = torrents;
            }
            else if (url.Contains("archiver.php", StringComparison.OrdinalIgnoreCase))
            {
                details.ArchiveUrl = EhUrls.Absolute(site, url);
            }
        }
    }

    /// <summary>Comments on the detail page: #cdiv → div.c1 blocks.</summary>
    public static void ParseComments(HtmlNode document, EhGalleryDetails details)
    {
        HtmlNode? container = document.FirstDescendantById("cdiv");
        if (container is null) return;

        foreach (HtmlNode block in container.DescendantsByClass("c1"))
        {
            HtmlNode? body = block.FirstDescendantByClass("c6");
            if (body is null) continue;

            var parts = ParseCommentBody(body, details);
            var edited = block.FirstDescendantByClass("c8");
            var comment = new EhComment
            {
                Parts = parts,
                Text = string.Concat(parts.Select(part => part.Text)),
                IsEdited = edited != null,
                EditedAt = edited?.FirstDescendant("strong")?.InnerText ?? "",
            };

            string id = body.Id;
            if (id.StartsWith("comment_", StringComparison.Ordinal) &&
                long.TryParse(id["comment_".Length..], out long commentId))
            {
                comment.Id = commentId;
            }

            HtmlNode? meta = block.FirstDescendantByClass("c3");
            if (meta is not null)
            {
                HtmlNode? user = meta.FirstDescendant("a");
                comment.User = Clean(user?.InnerText ?? string.Empty);

                Match posted = CommentPostedRegex().Match(Clean(meta.InnerText));
                if (posted.Success) comment.Posted = posted.Groups[1].Value.Trim();
            }

            HtmlNode? score = block.FirstDescendantByClass("c5");
            if (score is not null)
            {
                Match number = SignedNumberRegex().Match(Clean(score.InnerText));
                if (number.Success && int.TryParse(number.Groups[1].Value.TrimStart('+'), out int points))
                {
                    comment.Score = points;
                }
            }

            HtmlNode? votes = block.FirstDescendantByClass("c7");
            if (votes is not null) comment.VoteDetail = Clean(votes.InnerText);

            // .c4 only exists for signed-in users and carries Vote+ / Vote- / Edit.
            HtmlNode? actions = block.FirstDescendantByClass("c4");
            if (actions is not null)
            {
                foreach (HtmlNode action in actions.Descendants("a"))
                {
                    string text = Clean(action.InnerText);
                    bool selected = !string.IsNullOrWhiteSpace(action.GetAttribute("style"));
                    if (text.Equals("Vote+", StringComparison.OrdinalIgnoreCase))
                    {
                        comment.CanVoteUp = true;
                        if (selected) comment.Vote = 1;
                    }
                    else if (text.Equals("Vote-", StringComparison.OrdinalIgnoreCase))
                    {
                        comment.CanVoteDown = true;
                        if (selected) comment.Vote = -1;
                    }
                    else if (text.Equals("Edit", StringComparison.OrdinalIgnoreCase)) comment.CanEdit = true;
                }
            }

            details.Comments.Add(comment);
        }

        HtmlNode? header = container.FirstDescendantById("chd");
        if (header is not null)
        {
            details.HasMoreComments = header.InnerText.Contains("click to show all", StringComparison.OrdinalIgnoreCase);
        }

        details.CanPostComment = container.FirstDescendantById("postnewcomment") is not null ||
            header?.InnerText.Contains("Post New Comment", StringComparison.OrdinalIgnoreCase) == true ||
            document.Descendants("textarea").Any(n => n.GetAttribute("name") == "commenttext_new");
    }

    // --------------------------------------------------------------- torrents

    /// <summary>Parses gallerytorrents.php: one &lt;form&gt; per torrent listing.</summary>
    public static EhTorrentList ParseTorrents(string html, EhSite site)
    {
        var list = new EhTorrentList();
        HtmlNode document = HtmlLite.Parse(html);

        foreach (HtmlNode form in document.Descendants("form"))
        {
            HtmlNode? link = form.Descendants("a").FirstOrDefault(a =>
                a.GetAttribute("href").Contains("/get/", StringComparison.OrdinalIgnoreCase));
            if (link is null) continue;

            string href = NormalizeUrl(link.GetAttribute("href"));
            int query = href.IndexOf("?p=", StringComparison.Ordinal);
            if (query > 0) href = href[..query];

            var torrent = new EhTorrent
            {
                Name = Clean(link.InnerText),
                Url = href,
            };

            foreach (HtmlNode cell in form.Descendants("td"))
            {
                string text = Clean(cell.InnerText);
                if (text.Length == 0) continue;
                if (text.StartsWith("Posted:", StringComparison.OrdinalIgnoreCase))
                {
                    torrent.Posted = text["Posted:".Length..].Trim();
                }
                else if (text.StartsWith("Size:", StringComparison.OrdinalIgnoreCase))
                {
                    torrent.Size = text["Size:".Length..].Trim();
                }
                else if (text.StartsWith("Seeds:", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(text["Seeds:".Length..].Trim(), out int seeds)) torrent.Seeds = seeds;
                }
                else if (text.StartsWith("Peers:", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(text["Peers:".Length..].Trim(), out int peers)) torrent.Peers = peers;
                }
                else if (text.StartsWith("Downloads:", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(text["Downloads:".Length..].Trim(), out int downloads)) torrent.Downloads = downloads;
                }
                else if (text.StartsWith("Uploader:", StringComparison.OrdinalIgnoreCase))
                {
                    torrent.Uploader = text["Uploader:".Length..].Trim();
                }
            }

            if (torrent.Url.Length > 0) list.Items.Add(torrent);
        }

        if (list.Items.Count == 0)
        {
            list.RequiresSignIn = html.Contains("requires you to log on", StringComparison.OrdinalIgnoreCase);
            list.Message = DetectMessage(html) ?? (list.RequiresSignIn ? "需要登录后查看种子" : "没有种子");
        }

        return list;
    }

    // --------------------------------------------------------------- archives

    /// <summary>Parses archiver.php: the option list plus the <c>or</c> form token.</summary>
    public static EhArchivePage ParseArchivePage(string html, EhSite site)
    {
        var page = new EhArchivePage();
        HtmlNode document = HtmlLite.Parse(html);

        if (html.Contains("requires you to log on", StringComparison.OrdinalIgnoreCase))
        {
            page.RequiresSignIn = true;
            page.Message = "归档下载需要登录 E-Hentai 账号";
            return page;
        }

        var funds = document.Descendants("p").FirstOrDefault(n => n.InnerText.Contains(" GP", StringComparison.OrdinalIgnoreCase)
            && n.InnerText.Contains(" Credits", StringComparison.OrdinalIgnoreCase));
        if (funds != null) page.Funds = Clean(funds.InnerText.Replace("[?]", ""));

        // 直下的 org 与 H@H 的 org 同名，但提交字段、费用及接收端不同。
        foreach (HtmlNode direct in document.Descendants("form"))
        {
            string? key = direct.Descendants("input").FirstOrDefault(n => n.GetAttribute("name") == "dltype")?.GetAttribute("value");
            if (key is not ("org" or "res")) continue;
            var button = direct.Descendants("input").FirstOrDefault(n => n.GetAttribute("name") == "dlcheck");
            if (button is null || button.Attributes.ContainsKey("disabled")) continue;
            string check = button.GetAttribute("value");
            if (string.IsNullOrWhiteSpace(check)) continue;
            var column = direct.Parent;
            page.Options.Add(new()
            {
                Key = key, Label = check, DownloadCheck = check, Or = ArchiveToken(direct),
                Cost = column?.FirstDescendant("div")?.FirstDescendant("strong")?.InnerText ?? "",
                Size = column?.FirstDescendant("p")?.FirstDescendant("strong")?.InnerText ?? "",
            });
        }

        if (document.FirstDescendantById("hathdl_form") is { } form)
        {
            page.Or = ArchiveToken(form);
            // 站点也会先关闭空表单，再用它后面的表格触发 do_hathdl。
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (HtmlNode anchor in document.Descendants("a"))
            {
                Match key = ArchiveKeyRegex().Match(anchor.GetAttribute("onclick"));
                string label = Clean(anchor.InnerText);
                if (!key.Success || label.Length == 0 || !seen.Add(key.Groups[1].Value)) continue;
                var cell = anchor.AncestorOrSelf(n => n.Name == "td");
                var lines = cell?.Descendants("p").Take(3).ToArray();
                page.Options.Add(new()
                {
                    Key = key.Groups[1].Value, Label = label, Or = page.Or,
                    Size = lines is { Length: >= 2 } ? lines[1].InnerText : "",
                    Cost = lines is { Length: >= 3 } ? lines[2].InnerText : "",
                });
            }
        }

        if (page.Options.Count == 0)
        {
            page.DownloadUrl = FindArchiveLink(document, site);
            page.Generated = page.DownloadUrl.Length > 0;
            if (!page.Generated) page.Message = DetectMessage(html) ?? document.FirstDescendantById("db")?.InnerText ?? "没有可用的归档格式";
        }
        return page;
    }

    private static string ArchiveToken(HtmlNode form) =>
        Uri.UnescapeDataString(ArchiveOrRegex().Match(form.GetAttribute("action")).Groups[1].Value);

    [GeneratedRegex("""\bdocument\.location\s*=\s*["']([^"']+)["']""", RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveContinueRegex();

    // 普通归档有时先返回一段定向到下载节点的脚本。只读取目标，绝不执行站点脚本。
    internal static Uri? ArchiveContinuation(string html, Uri origin)
    {
        foreach (var script in HtmlLite.Parse(html).Descendants("script"))
        {
            Match match = ArchiveContinueRegex().Match(script.Children.FirstOrDefault()?.Text ?? "");
            if (match.Success && WebLink(origin, match.Groups[1].Value) is { } url && IsArchiveHost(url)) return url;
        }
        return null;
    }

    internal static bool IsArchiveHost(Uri uri) =>
        uri.Scheme == "https" && uri.UserInfo.Length == 0 && (uri.Host is "e-hentai.org" or "exhentai.org" ||
        uri.Host.EndsWith(".e-hentai.org", StringComparison.Ordinal) || uri.Host.EndsWith(".exhentai.org", StringComparison.Ordinal) ||
        uri.Host.EndsWith(".hath.network", StringComparison.Ordinal) || uri.Host.EndsWith(".hentaiathome.net", StringComparison.Ordinal));

    /// <summary>Classifies the archiver POST response.</summary>
    public static EhArchiveResult ParseArchiveResult(string html, EhSite site, bool direct = false, Uri? responseUri = null)
    {
        if (html.Contains("requires you to log on", StringComparison.OrdinalIgnoreCase))
        {
            return new EhArchiveResult { Message = "归档下载需要登录" };
        }

        if (HathClientRequiredRegex().IsMatch(html))
        {
            return new EhArchiveResult
            {
                NeedsHathClient = true,
                Message = "该归档需要 H@H 客户端：请先在站点分配 H@H 客户端，或改用普通下载",
            };
        }

        HtmlNode document = HtmlLite.Parse(html);
        string link = FindArchiveLink(document, site, responseUri);
        if (link.Length > 0)
        {
            return new EhArchiveResult { Success = true, DownloadUrl = link, Message = "归档已生成" };
        }

        string? message = DetectMessage(html);
        if (message is not null)
        {
            return new EhArchiveResult { Message = message };
        }

        if (!direct && (html.Contains("being generated", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("queued", StringComparison.OrdinalIgnoreCase) ||
                        html.Contains("download has been started", StringComparison.OrdinalIgnoreCase)))
            return new EhArchiveResult { Success = true, Queued = true, Message = "已提交 H@H 请求，请在分配的客户端查看" };
        return new EhArchiveResult { Message = "未能确认归档结果，请先在站点核实，避免重复付费" };
    }

    private static string FindArchiveLink(HtmlNode document, EhSite site, Uri? responseUri = null)
    {
        var origin = responseUri ?? new Uri(EhUrls.Base(site) + "/archiver.php");
        foreach (HtmlNode anchor in document.Descendants("a"))
        {
            string href = anchor.GetAttribute("href");
            if (WebLink(origin, href) is not { } link || href.StartsWith('#') || !IsArchiveHost(link)) continue;
            if (link.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                anchor.InnerText.Contains("Click Here To Start Downloading", StringComparison.OrdinalIgnoreCase))
                return link.AbsoluteUri;
        }
        return string.Empty;
    }

    // ------------------------------------------------------------ page list

    public static bool TryParsePageList(
        string html,
        EhSite site,
        int pageIndex,
        out EhPageList list,
        out string? error,
        long? expectedGid = null)
    {
        list = ReadPreviews(HtmlLite.Parse(html), site, pageIndex, expectedGid, 0);
        error = list.Pages.Count == 0 ? DetectMessage(html) ?? "页面列表为空" : null;
        return list.Pages.Count != 0;
    }

    [GeneratedRegex(@"^\s*(-?\d+)(?:px)?\s+(-?\d+)(?:px)?(?:\s|;|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpriteOffsetsRegex();

    private static EhPageList ReadPreviews(HtmlNode document, EhSite site, int pageIndex, long? expectedGid, int expectedPages)
    {
        var list = new EhPageList { PageIndex = pageIndex };
        HtmlNode? gdt = document.FirstDescendantById("gdt") ?? document.FirstDescendantByClass("gdt");
        if (gdt == null) return list;
        var origin = new Uri(EhUrls.Home(site));
        var seen = new HashSet<int>();
        foreach (HtmlNode anchor in gdt.Descendants("a"))
        {
            Uri? viewer = WebLink(origin, anchor.GetAttribute("href"));
            if (viewer == null || viewer.Host != origin.Host || !viewer.IsDefaultPort ||
                !viewer.AbsolutePath.StartsWith("/s/", StringComparison.OrdinalIgnoreCase) ||
                !EhUrls.TryParseImageHref(viewer.AbsolutePath, out string hash, out long gid, out int number) ||
                (expectedGid.HasValue && gid != expectedGid.Value) || !seen.Add(number)) continue;

            // 新布局用 a 内的 div，旧版合图把 a 放在带背景的 div 中。
            HtmlNode? box = anchor.FirstDescendant("div") ?? anchor.Parent;
            string style = box?.GetAttribute("style") ?? "";
            Match size = ThumbBoxRegex().Match(style);
            int.TryParse(size.Groups[1].Value, out int width);
            int.TryParse(size.Groups[2].Value, out int height);
            int x = 0, y = 0;
            Uri? thumbnail = null;
            Match background = CoverBackgroundRegex().Match(style);
            if (background.Success)
            {
                Match offset = SpriteOffsetsRegex().Match(style[(background.Index + background.Length)..]);
                if (offset.Success && int.TryParse(offset.Groups[1].Value, out int left) &&
                    int.TryParse(offset.Groups[2].Value, out int top) && left is <= 0 and > int.MinValue &&
                    top is <= 0 and > int.MinValue && width > 0 && height > 0)
                {
                    x = -left;
                    y = -top;
                    thumbnail = WebLink(origin, background.Groups["url"].Value);
                }
            }
            else if (anchor.FirstDescendant("img") is { } image)
            {
                thumbnail = WebLink(origin, image.GetAttribute("data-src")) ?? WebLink(origin, image.GetAttribute("src"));
                if (width == 0) int.TryParse(image.GetAttribute("width"), out width);
                if (height == 0) int.TryParse(image.GetAttribute("height"), out height);
            }

            list.Pages.Add(new EhPageRef
            {
                Hash = hash, Gid = gid, Page = number, PageUrl = viewer.AbsoluteUri,
                ThumbUrl = thumbnail?.AbsoluteUri ?? "", IsSprite = background.Success,
                ThumbX = x, ThumbY = y, Width = width, Height = height,
            });
        }

        if (list.Pages.Count == 0) return list;
        list.Pages.Sort((a, b) => a.Page.CompareTo(b.Page));
        // 评论也可能含 ?p= 链接。只从站点的分页栏读取目标，避免把链接当成预览页数。
        int last = -1;
        var pagination = document.FirstDescendantByClass("ptt") ?? document.FirstDescendantByClass("ptb");
        if (pagination != null)
        {
            foreach (HtmlNode link in pagination.Descendants("a"))
            {
                Match match = PageParamRegex().Match(link.GetAttribute("href"));
                if (match.Success && int.TryParse(match.Groups[1].Value, out int index) && index < int.MaxValue)
                    last = Math.Max(index, last);
            }
        }

        int maxPage = list.Pages[^1].Page;
        int lastShown = maxPage;
        if (document.FirstDescendantByClass("gpc") is { } counter)
        {
            Match total = TotalImagesRegex().Match(counter.InnerText);
            if (total.Success && int.TryParse(total.Groups[3].Value.Replace(",", ""), out int images) && images >= maxPage)
            {
                if (expectedPages <= 0) expectedPages = images;
                if (int.TryParse(total.Groups[1].Value.Replace(",", ""), out int start) &&
                    int.TryParse(total.Groups[2].Value.Replace(",", ""), out int end) &&
                    start > 0 && start <= list.Pages[0].Page && end >= maxPage && end <= expectedPages)
                {
                    lastShown = end;
                    if (pageIndex == 0 && start == 1) list.GroupSize = end;
                }
            }
        }

        list.TotalPages = expectedPages;
        if (expectedPages > 0)
        {
            list.HasMore = lastShown < expectedPages;
            if (!list.HasMore) last = pageIndex;
            else if (list.GroupSize > 0) last = (expectedPages - 1) / list.GroupSize;
            else if (pageIndex == 0 && last <= 0) last = (expectedPages - 1) / maxPage;
        }
        else list.HasMore = last >= 0 ? last > pageIndex : list.Pages.Count >= 15;
        list.LastPageIndex = last;
        return list;
    }

    // ------------------------------------------------------------ image page

    public static bool TryParseImagePage(string html, out string imageUrl, out string? nlKey, out string? error)
    {
        imageUrl = string.Empty;
        nlKey = null;
        error = null;

        HtmlNode document = HtmlLite.Parse(html);

        // nl 是站点给出的换源键（onerror / loadfail 链接）。即使本次没有 #img
        // 也要解析出来，调用方才能带它重新请求并让站点换一个 H@H 节点。
        Match nl = NlKeyRegex().Match(html);
        if (nl.Success) nlKey = nl.Groups[1].Value;

        HtmlNode? image = document.FirstDescendantById("img");
        if (image is null)
        {
            error = DetectMessage(html) ?? "未找到图片";
            return false;
        }

        imageUrl = NormalizeUrl(image.GetAttribute("src"));

        if (imageUrl.Length == 0)
        {
            error = "图片地址为空";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Reads the account's image limits from home.php. When nothing is throttled
    /// the page prints no numbers at all, only "No restrictions are currently in
    /// effect"; otherwise it prints current usage as "used / maximum". The
    /// surrounding markup has changed several times, so this only anchors on the
    /// label and the first number pair after it.
    /// </summary>
    public static bool TryParseImageLimits(string html, out EhImageLimits limits)
    {
        limits = new EhImageLimits(0, 0);
        if (string.IsNullOrEmpty(html)) return false;

        string text = HtmlLite.Parse(html).InnerText;
        int label = text.IndexOf("Image Limits", StringComparison.OrdinalIgnoreCase);
        if (label < 0) return false;

        ReadOnlySpan<char> window = text.AsSpan(label);
        if (window.Length > 1200) window = window[..1200];

        // 额度正常时站点不打印数字，只说明「当前没有限制」。用两个关键短语
        // 判定，避免相邻标签把整句拆开导致漏读。
        if (window.Contains("No restrictions", StringComparison.OrdinalIgnoreCase) &&
            window.Contains("in effect", StringComparison.OrdinalIgnoreCase))
        {
            limits = EhImageLimits.Unrestricted;
            return true;
        }

        Match match = ImageLimitPairRegex().Match(window.ToString());
        if (!match.Success) return false;
        if (!TryParseCount(match.Groups[1].Value, out int used) ||
            !TryParseCount(match.Groups[2].Value, out int maximum) || maximum <= 0) return false;

        limits = new EhImageLimits(used, maximum);
        return true;
    }

    private static bool TryParseCount(string text, out int value) =>
        int.TryParse(text.Replace(",", string.Empty), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Reads the favourite state from #favoritelink. The link reads "Add to
    /// Favorites" when the gallery is not in any slot, and the slot's name
    /// ("Favorite 3", or the user's custom name) when it is.
    /// </summary>
    private static void ParseFavoriteState(HtmlNode document, EhGalleryDetails details)
    {
        HtmlNode? link = document.FirstDescendantById("favoritelink");
        string text = Clean(link?.InnerText ?? string.Empty);
        if (text.Length == 0)
        {
            HtmlNode? block = document.FirstDescendantById("gdf");
            text = Clean(block?.InnerText ?? string.Empty);
        }

        if (text.Length == 0) return;

        details.FavoriteName = text;
        details.IsFavorited = !text.Contains("Add to Favorites", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads the currently selected favorite slot from the popup HTML.</summary>
    public static int ParseFavoriteSlot(string html)
    {
        Match match = SelectedFavSlotRegex().Match(html);
        if (match.Success && int.TryParse(match.Groups["slot"].Value, out int slot)) return slot;

        foreach (Match radio in Regex.Matches(html,
                     "<input[^>]*name=\"favcat\"[^>]*value=\"(?<slot>[0-9]+)\"[^>]*checked",
                     RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            if (int.TryParse(radio.Groups["slot"].Value, out slot)) return slot;
        }

        return -1;
    }

    /// <summary>
    /// Reads the existing favourite note (textarea[name=favnote]) so a category
    /// change never silently clears the note the user wrote on the site.
    /// </summary>
    public static string ParseFavoriteNote(string html)
    {
        HtmlNode document = HtmlLite.Parse(html);
        HtmlNode? area = document.Descendants("textarea")
            .FirstOrDefault(n => string.Equals(n.GetAttribute("name"), "favnote", StringComparison.OrdinalIgnoreCase));
        if (area is null) return string.Empty;
        return System.Net.WebUtility.HtmlDecode(area.InnerText).Trim();
    }

    public static string? DetectMessage(string html)
    {
        if (html.Contains("Sad Panda", StringComparison.OrdinalIgnoreCase))
        {
            return "ExHentai 拒绝访问（Sad Panda）：请先登录，并确认账号可访问 ExHentai";
        }

        if (html.Contains("Your IP address has been temporarily banned", StringComparison.OrdinalIgnoreCase))
        {
            return "IP 已被临时封禁，请稍后再试或检查代理";
        }

        if (html.Contains("You have exceeded your image viewing limits", StringComparison.OrdinalIgnoreCase))
        {
            return "图片配额已用尽，请等待或使用账号配额";
        }

        if (html.Contains("This gallery is unavailable", StringComparison.OrdinalIgnoreCase))
        {
            return GalleryUnavailableMessage;
        }

        if (html.Contains("Key missing, or incorrect key provided", StringComparison.OrdinalIgnoreCase))
        {
            return "链接密钥无效";
        }

        if (html.Contains("No hits found", StringComparison.OrdinalIgnoreCase))
        {
            return "没有匹配结果";
        }

        return null;
    }

    /// <summary>站点对已删除 / 需更高权限画廊的固定答复。</summary>
    public const string GalleryUnavailableMessage = "画廊不可用（可能已删除或需登录）";

    /// <summary>
    /// 只认这条完整理由：其它失败（网络、配额、解析）都可能是暂时问题，
    /// 不应被归入「画廊不可用」。
    /// </summary>
    public static bool IsGalleryUnavailableMessage(string? message) =>
        string.Equals(message, GalleryUnavailableMessage, StringComparison.Ordinal);

    private static string NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        string trimmed = url.Trim().Replace("&amp;", "&");
        if (trimmed.StartsWith("//", StringComparison.Ordinal)) trimmed = "https:" + trimmed;
        if (trimmed.StartsWith('/') && !trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            trimmed = EhUrls.EHentaiBase + trimmed;
        }

        return trimmed;
    }

    private static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return Regex.Replace(text, @"\s+", " ").Trim();
    }
}
