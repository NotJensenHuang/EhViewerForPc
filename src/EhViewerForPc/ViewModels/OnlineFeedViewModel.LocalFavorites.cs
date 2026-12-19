using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed partial class OnlineFeedViewModel
{
    public bool IsLocalFavorites => IsFavorites && _selectedTab?.Key == "local";
    public bool IsCloudFavorites => IsFavorites && !IsLocalFavorites;

    private async Task LoadLocalFavoritesAsync()
    {
        var generation = ++_requestGeneration;
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        var query = FavoriteQuery.Trim();
        var site = _host.Site;
        IsBusy = true;
        StatusText = "正在读取本地收藏…";
        try
        {
            var page = await Task.Run(() =>
            {
                var results = new EhGalleryListPage();
                foreach (var id in _services.Progress.FavoriteIds())
                {
                    token.ThrowIfCancellationRequested();
                    var work = _services.Works.Get(id);
                    if (work is not { Gid: > 0, Token.Length: > 0 }) continue;
                    var meta = work.Metadata;
                    if (query.Length > 0 && !id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !work.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        meta?.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)) != true) continue;
                    var item = new EhGallerySummary
                    {
                        JapaneseTitle = meta?.JapaneseTitle ?? "",
                        Gid = work.Gid.Value, Site = work.OriginSite ?? site, Token = work.Token, Title = work.Title,
                        ThumbUrl = work.ThumbnailUrl, Pages = work.PageCount, Category = meta?.Category ?? "",
                        Rating = meta?.Rating ?? 0, Posted = meta?.Posted ?? "", Uploader = meta?.Uploader ?? "",
                    };
                    if (meta != null) item.Tags.AddRange(meta.Tags);
                    results.Items.Add(item);
                }
                results.Items.Sort((a, b) => b.Gid.CompareTo(a.Gid));
                results.StatusMessage = $"本地收藏 {results.Items.Count} 项 · 无画廊链接的作品请在本地库查看";
                return results;
            }, token);
            if (!_disposed && generation == _requestGeneration) ApplyPage(page, "", reset: false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_disposed && generation == _requestGeneration) StatusText = $"读取本地收藏失败，{error.Message}";
        }
        finally
        {
            if (!_disposed && generation == _requestGeneration) IsBusy = false;
        }
    }

    private void SetLocalFavorite(EhGallerySummary summary, bool add)
    {
        if (summary.Gid <= 0 || (add && string.IsNullOrWhiteSpace(summary.Token)))
            throw new ArgumentException("缺少画廊标识或令牌");
        string id = summary.Gid.ToString();
        if (add)
        {
            var work = _services.Works.Get(id) ?? new WorkRecord { WorkId = id, Gid = summary.Gid };
            work.OriginSite = summary.Site ?? _host.Site;
            // 使用读者选中的站点与令牌导航，旧详情只用于展示，等待在线详情重新确认语言。
            if (work.Token != summary.Token) work.Metadata?.MarkLanguageUnverified();
            work.Token = summary.Token;
            if (work.Title.Length == 0) work.Title = summary.Title;
            if (work.PageCount <= 0) work.PageCount = summary.Pages;
            if (work.ThumbnailUrl.Length == 0) work.ThumbnailUrl = summary.ThumbUrl;
            work.Metadata ??= new GalleryMetadata
            {
                Category = summary.Category, Posted = summary.Posted, Uploader = summary.Uploader,
                Rating = summary.Rating, Tags = summary.Tags.ToArray(),
            };
            _services.Works.Upsert(work);
        }
        if (_services.Progress.Favorite(id) != add) _services.Progress.ToggleFavorite(id);
    }
}
