using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed class GalleryPreviewItem
{
    public required int Number { get; init; }
    public required IRelayCommand ReadCommand { get; init; }
    public IImageRequest? Thumbnail { get; init; }
    public string Label => $"第 {Number} 页";
    public bool HasImage => Thumbnail != null;
}

public sealed partial class OnlineGalleryViewModel
{
    private EhPageList? _previewPage;
    private CancellationTokenSource? _previewLoad;
    private bool _expanded;
    private int _lastPreviewIndex = -1;
    private string _previewInput = "1";
    private string _previewStatus = "";
    private int? _failedIndex;

    public IReadOnlyList<GalleryPreviewItem> PreviewItems { get; private set; } = [];
    public bool PreviewsExpanded => _expanded;
    public bool HasDetails => _details != null;
    public bool LoadingPreview => _previewLoad != null;
    public bool CanPreviousPreview => !LoadingPreview && _previewPage is { PageIndex: > 0 };
    public bool CanNextPreview => !LoadingPreview && _previewPage is { } current &&
        (_lastPreviewIndex >= 0 ? current.PageIndex < _lastPreviewIndex : current.HasMore);
    public bool CanRetryPreview => !LoadingPreview && _failedIndex.HasValue;
    public string PreviewButtonText => _expanded ? "收起预览" : "展开预览";
    public string PreviewPosition => _previewPage is not { Pages.Count: > 0 } current ? "按页浏览缩略图" :
        $"第 {current.PageIndex + 1}{(_lastPreviewIndex < 0 ? "" : $" / {_lastPreviewIndex + 1}")} 组 · 第 {current.Pages[0].Page}–{current.Pages[^1].Page} 页";

    public string PreviewInput
    {
        get => _previewInput;
        set => SetProperty(ref _previewInput, value);
    }

    public string PreviewStatus
    {
        get => _previewStatus;
        private set
        {
            if (SetProperty(ref _previewStatus, value)) OnPropertyChanged(nameof(HasPreviewStatus));
        }
    }

    public bool HasPreviewStatus => PreviewStatus.Length != 0;

    private void ResetPreviews(EhGalleryDetails details)
    {
        CancelPreviewLoad();
        _previewPage = details.FirstPreview;
        _lastPreviewIndex = details.FirstPreview?.LastPageIndex ?? -1;
        _failedIndex = null;
        PreviewInput = "1";
        PreviewStatus = "";
        if (_previewPage == null) _expanded = false;
        ShowPreviewItems();
        RaisePreviewState();
    }

    private void CancelPreviewLoad()
    {
        var pending = _previewLoad;
        _previewLoad = null;
        pending?.Cancel();
    }

    private void RaisePreviewState()
    {
        OnPropertyChanged(nameof(PreviewsExpanded));
        OnPropertyChanged(nameof(LoadingPreview));
        OnPropertyChanged(nameof(CanPreviousPreview));
        OnPropertyChanged(nameof(CanNextPreview));
        OnPropertyChanged(nameof(CanRetryPreview));
        OnPropertyChanged(nameof(PreviewButtonText));
        OnPropertyChanged(nameof(PreviewPosition));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TogglePreviewsAsync()
    {
        if (_disposed || _details == null) return;
        _expanded = !_expanded;
        CancelPreviewLoad();
        PreviewStatus = "";
        _failedIndex = null;
        ShowPreviewItems();
        RaisePreviewState();
        if (_expanded && _previewPage == null) await LoadPreviewAsync(0);
    }

    [RelayCommand]
    private Task PreviousPreviewAsync() => CanPreviousPreview ? LoadPreviewAsync(_previewPage!.PageIndex - 1) : Task.CompletedTask;

    [RelayCommand]
    private Task NextPreviewAsync() => CanNextPreview ? LoadPreviewAsync(_previewPage!.PageIndex + 1) : Task.CompletedTask;

    [RelayCommand]
    private Task RetryPreviewAsync() => _failedIndex is int index ? LoadPreviewAsync(index) : Task.CompletedTask;

    [RelayCommand]
    private Task JumpPreviewAsync()
    {
        if (_disposed || !_expanded || LoadingPreview) return Task.CompletedTask;
        if (!int.TryParse(PreviewInput.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int group) ||
            group < 1 || (_lastPreviewIndex >= 0 && group > _lastPreviewIndex + 1) ||
            (_lastPreviewIndex < 0 && _details is { Pages: > 0 } gallery && group > gallery.Pages))
        {
            PreviewStatus = _lastPreviewIndex >= 0 ? $"请输入 1 到 {_lastPreviewIndex + 1} 之间的预览组号" : "请输入有效的预览组号";
            return Task.CompletedTask;
        }
        return LoadPreviewAsync(group - 1);
    }

    private async Task LoadPreviewAsync(int index)
    {
        if (_disposed || !_expanded || LoadingPreview || _details is not { } details) return;
        _failedIndex = null;
        PreviewStatus = "";
        if (index == _previewPage?.PageIndex)
        {
            RaisePreviewState();
            return;
        }

        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewLoad = pending;
        RaisePreviewState();
        try
        {
            var page = index == 0 && details.FirstPreview != null ? details.FirstPreview :
                await _services.Online.GetPageListAsync(details.Gid, details.Token, index, pending.Token, details.Site);
            if (_disposed || pending.IsCancellationRequested || _previewLoad != pending) return;
            int size = details.FirstPreview?.GroupSize ?? 0;
            long offset = (long)index * size;
            if (page.Pages.Count == 0 || (index > 0 && page.Pages[0].Page == 1) ||
                (details.Pages > 0 && page.Pages[^1].Page > details.Pages) ||
                (size > 0 && (page.Pages[0].Page <= offset || page.Pages[^1].Page > offset + size)))
                throw new EhException("站点未返回所选预览组");

            if (index == 0) details.FirstPreview = page;
            if (page.LastPageIndex >= 0) _lastPreviewIndex = Math.Max(_lastPreviewIndex, page.LastPageIndex);
            if (details.Pages > 0 && page.Pages[^1].Page == details.Pages) _lastPreviewIndex = index;
            _previewPage = page;
            PreviewInput = (index + 1).ToString(CultureInfo.InvariantCulture);
            ShowPreviewItems();
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or EhException or OperationCanceledException)
        {
            if (_previewLoad != pending) return;
            _failedIndex = index;
            PreviewStatus = $"第 {index + 1} 组加载失败，{ex.Message}";
        }
        finally
        {
            if (_previewLoad == pending)
            {
                _previewLoad = null;
                RaisePreviewState();
            }
        }
    }

    private void ShowPreviewItems()
    {
        if (!_expanded || _previewPage == null || _details == null)
        {
            PreviewItems = [];
            OnPropertyChanged(nameof(PreviewItems));
            return;
        }

        var sheets = new Dictionary<string, PreviewSheet>(StringComparer.Ordinal);
        var items = new List<GalleryPreviewItem>(_previewPage.Pages.Count);
        var group = _previewPage;
        foreach (var page in group.Pages)
        {
            if (page.Gid != _details.Gid || page.Page <= 0 || (_details.Pages > 0 && page.Page > _details.Pages)) continue;
            IImageRequest? thumbnail = null;
            if (page.ThumbUrl.Length > 0)
            {
                if (page.IsSprite)
                {
                    if (!sheets.TryGetValue(page.ThumbUrl, out var sheet))
                    {
                        sheet = new PreviewSheet(_services.OnlineImages.CreateThumbnailRequest(page.ThumbUrl, site: _details.Site));
                        sheets.Add(page.ThumbUrl, sheet);
                    }
                    thumbnail = sheet.Slice(page);
                }
                else thumbnail = _services.OnlineImages.CreateThumbnailRequest(page.ThumbUrl, site: _details.Site);
            }

            items.Add(new()
            {
                Number = page.Page,
                Thumbnail = thumbnail,
                ReadCommand = new RelayCommand(() =>
                {
                    // 预览分组按站点分页，阅读器按原始页号。缺失引用不应令后面的页号前移。
                    if (_expanded && group == _previewPage && !LoadingPreview) StartOnlineReading(page.Page);
                }),
            });
        }
        PreviewItems = items;
        OnPropertyChanged(nameof(PreviewItems));
    }
}
