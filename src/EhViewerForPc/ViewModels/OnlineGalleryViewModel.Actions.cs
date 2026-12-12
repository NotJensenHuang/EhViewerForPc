using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed partial class OnlineGalleryViewModel
{
    public bool CanSearchCover => CoverRequest is RemoteImageRequest;
    internal IImageRequest? CommentImageRequest(Uri image) => _disposed ? null :
        _services.OnlineImages.CreateThumbnailRequest(image.AbsoluteUri, site: _details?.Site ?? _summary.Site);
    public string LocalFavoriteText => _services.Progress.Favorite(Gid.ToString()) ? "取消本地收藏" : "加入本地收藏";

    [RelayCommand]
    private void ToggleLocalFavorite()
    {
        if (_disposed || _details == null) return;
        _services.Progress.ToggleFavorite(Gid.ToString());
        _services.TrySaveProgress(out _);
        _host.RefreshFavoriteBadges(new HashSet<long> { Gid });
        OnPropertyChanged(nameof(LocalFavoriteText));
    }

    private bool _ratingVisible;

    [RelayCommand]
    private void HideUploader()
    {
        if (_disposed || _details == null || _host is not ShellViewModel shell || shell.Settings.IsSaving) return;
        if (string.IsNullOrWhiteSpace(_details.Uploader)) { StatusText = "没有上传者信息"; return; }
        StatusText = shell.Settings.AddHiddenTag(_details.Uploader, FilterTarget.Uploader)
            ? "上传者已加入本机过滤，刷新列表后生效" : "已有相同的上传者规则";
    }

    private void BuildMetadata(EhGalleryDetails details, bool persist = true)
    {
        var work = WorkRecord.FromDetails(details);
        if (persist) _services.Works.Upsert(work);
        _ratingVisible = ShowGalleryRating;
        var site = details.Site ?? _summary.Site ?? _host.Site;
        var category = EhCategories.Parse(details.Category);
        Presentation.Apply(work, CoverRequest, showRating: _ratingVisible,
            categoryCommand: category is { } value ? new RelayCommand(() => Search(new()
            {
                CategoryMask = 1 << (int)value,
            })) : null,
            uploaderCommand: new RelayCommand(() => Search(new()
            {
                Mode = EhSearchMode.Uploader,
                Query = details.Uploader,
            })));

        foreach (var version in details.NewVersions)
        {
            AddLink("站点新版", version);
            if (version.Gid <= 0 || version.Gid == details.Gid || version.Token.Length == 0) continue;
            Presentation.Add("另下新版", $"下载 #{version.Gid}，保留旧版", new AsyncRelayCommand(async () =>
            {
                if (!_disposed && _details == details) await _host.DownloadAsync(version);
            }));
        }
        if (details.ParentGallery is { } parent) AddLink("父画廊", parent);
        else Presentation.Add("父画廊", details.Parent);
        Presentation.Add("可见性", details.Visible);
        Presentation.Add("收藏次数", details.Favorited);
        Presentation.Add("种子数", details.TorrentCount.ToString());
        Presentation.Add("种子地址", details.TorrentUrl);

        void Search(EhSearchRequest request)
        {
            if (_disposed || _details != details) return;
            request.AdvancedEnabled = false;
            _host.SearchOnline(site, request);
        }

        void AddLink(string label, EhGallerySummary gallery)
        {
            Presentation.Add(label, gallery.Title, new RelayCommand(() =>
            {
                if (!_disposed && _details == details) _host.OpenGallery(gallery);
            }));
        }
    }

    [RelayCommand]
    private Task SearchCoverAsync() => !_disposed && CoverRequest is RemoteImageRequest cover
        ? _host.PrepareCoverSearchAsync(cover, Gid) : Task.CompletedTask;

    [RelayCommand]
    private void FindSimilar()
    {
        if (_disposed || _details is not { } details) return;
        var request = SimilarSearch(details);
        if (request == null)
        {
            StatusText = "未找到可用于搜索的标题、作者标签或上传者";
            return;
        }
        _host.SearchOnline(details.Site ?? _summary.Site ?? _host.Site, request);
    }

    internal static EhSearchRequest? SimilarSearch(EhGalleryDetails details)
    {
        // 与移动端相同，去掉标题两端的分组标记和尾部章节号，只取竖线前的标题。
        ReadOnlySpan<char> title = details.Title.AsSpan().Trim();
        while (!title.IsEmpty)
        {
            char end = title[0] switch { '(' => ')', '[' => ']', '{' => '}', '~' => '~', _ => '\0' };
            int offset = end == '\0' ? -1 : title[1..].IndexOf(end);
            if (offset < 0) break;
            title = title[(offset + 2)..].TrimStart();
        }
        while (!title.IsEmpty)
        {
            char start = title[^1] switch { ')' => '(', ']' => '[', '}' => '{', '~' => '~', _ => '\0' };
            int offset = start == '\0' ? -1 : title[..^1].LastIndexOf(start);
            if (offset < 0) break;
            title = title[..offset].TrimEnd();
        }
        int chapter = title.LastIndexOf(" ch.", StringComparison.OrdinalIgnoreCase);
        if (chapter >= 0 && title[(chapter + 4)..].IndexOfAnyExcept(" 0123456789-") < 0)
            title = title[..chapter].TrimEnd();
        int separator = title.IndexOf('|');
        if (separator >= 0) title = title[..separator].TrimEnd();

        string keyword = title.ToString().Replace("\"", "").Trim();
        if (keyword.Length > 0) return new() { Query = $"\"{keyword}\"", AdvancedEnabled = false };
        var artist = details.Tags.FirstOrDefault(t =>
            t.Namespace.Equals("artist", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(t.Name));
        if (artist != null) return new() { Mode = EhSearchMode.Tag, Query = artist.SearchTerm, AdvancedEnabled = false };
        return string.IsNullOrWhiteSpace(details.Uploader) ? null :
            new() { Mode = EhSearchMode.Uploader, Query = details.Uploader, AdvancedEnabled = false };
    }
}
