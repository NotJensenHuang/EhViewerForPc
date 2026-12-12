using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed partial class OnlineFeedViewModel
{
    private enum BatchAction { Download, SaveLocal, RemoveLocal, Move, RemoveCloud, CopyCloud }
    private sealed record PendingBatch(BatchAction Action, OnlineGalleryItemViewModel[] Items,
        EhSite Site, string Member, int Slot, string Root, ImageQuality Quality);

    private readonly HashSet<OnlineGalleryItemViewModel> _selected = [];
    private CancellationTokenSource? _batchCancellation;
    private PendingBatch? _pendingBatch;
    private string? _favoriteAccount;
    private EhSite _favoriteSite;
    private bool _selecting;

    public bool Selecting => _selecting;
    public bool BatchBusy => _batchCancellation != null;
    public bool CanSelectItems => !BatchBusy && _pendingBatch == null;
    public bool CanConfirmBatch => !BatchBusy && _pendingBatch != null;
    public string SelectionLabel => $"已选 {_selected.Count} / {Items.Count} 项";
    public string SelectAllLabel => _selected.Count == Items.Count && Items.Count > 0 ? "清空选择" : "全选已加载";
    public IReadOnlyList<FeedOption> BatchTargets => IsFavorites ? Tabs.Take(10).ToArray() : [];

    [ObservableProperty] private FeedOption? _batchTarget;
    [ObservableProperty] private string _batchMessage = "";
    [ObservableProperty] private string _batchErrors = "";

    private void NotifyBatchState()
    {
        OnPropertyChanged(nameof(BatchBusy));
        OnPropertyChanged(nameof(CanSelectItems));
        OnPropertyChanged(nameof(CanConfirmBatch));
        NotifySelection();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(SelectAllLabel));
    }

    [RelayCommand]
    private void ToggleSelection()
    {
        if (_disposed || IsBusy || !CanSelectItems) return;
        if (Selecting) { ClearSelection(); return; }
        if (ShowRankingOverview) return;
        if (Items.Count == 0) { StatusText = "当前列表没有可选的作品"; return; }
        if (IsFavorites) BatchTarget = Tabs[Math.Max(0, _services.Settings.Online.DefaultFavoriteSlot)];
        SetSelecting(true);
    }

    private void ClearSelection()
    {
        if (!Selecting) return;
        foreach (var item in _selected) item.SelectedForBatch = false;
        _selected.Clear();
        _pendingBatch = null;
        BatchMessage = "";
        BatchErrors = "";
        SetSelecting(false);
    }

    private void SetSelecting(bool selecting)
    {
        _selecting = selecting;
        OnPropertyChanged(nameof(Selecting));
        foreach (var item in Items) item.RefreshSelectionMode();
        NotifyBatchState();
        NotifyLoadMoreState();
    }

    internal void ToggleItem(OnlineGalleryItemViewModel item)
    {
        if (_disposed || !Selecting || !CanSelectItems || !Items.Contains(item)) return;
        if (!_selected.Add(item)) _selected.Remove(item);
        item.SelectedForBatch = _selected.Contains(item);
        NotifySelection();
    }

    [RelayCommand]
    private void SelectAll()
    {
        if (_disposed || !Selecting || !CanSelectItems) return;
        bool select = _selected.Count < Items.Count;
        _selected.Clear();
        foreach (var item in Items)
        {
            if (select) _selected.Add(item);
            item.SelectedForBatch = select;
        }
        NotifySelection();
    }

    [RelayCommand]
    private void PrepareBatch(string? name)
    {
        if (_disposed || !Selecting || !CanSelectItems || !Enum.TryParse<BatchAction>(name, out var action)) return;
        BatchErrors = "";
        if (_selected.Count == 0) { BatchMessage = "请先点击要处理的画廊"; return; }
        int slot = -1;
        if (action is BatchAction.Move or BatchAction.CopyCloud)
        {
            if (!IsFavorites || BatchTarget == null || !int.TryParse(BatchTarget.Key, out slot) || slot is < 0 or > 9) return;
            if (action == BatchAction.Move && _favoriteSlot == slot)
            {
                BatchMessage = "请选择其他目标分组";
                return;
            }
        }
        string root = _services.Downloads.RootPath;
        var quality = _services.Settings.ImageQuality;
        var site = _host.Site;
        string host = new Uri(EhUrls.Home(site)).Host;
        string? operation = action switch
        {
            BatchAction.Download => $"加入下载队列（{(quality == ImageQuality.Original ? "原图" : "压缩图")}），跳过已有任务。下载目录为 {root}",
            BatchAction.SaveLocal when !IsLocalFavorites => "加入本地收藏，保留云端分组",
            BatchAction.RemoveLocal when IsLocalFavorites => "移出本地收藏，保留文件及阅读进度",
            BatchAction.CopyCloud when IsLocalFavorites => $"复制到 {host} 的“{BatchTarget!.Label}”，保留已有云端分类和备注",
            BatchAction.Move when IsCloudFavorites => $"移到 {host} 的“{BatchTarget!.Label}”",
            BatchAction.RemoveCloud when IsCloudFavorites => $"从 {host} 的云端收藏移除（含该条收藏备注）",
            _ => null,
        };
        if (operation == null) return;
        string member = _services.Online.Session.UserName;
        if (action is BatchAction.CopyCloud or BatchAction.Move or BatchAction.RemoveCloud)
        {
            if (!_services.Online.IsSignedIn) { BatchMessage = "请先登录后刷新收藏"; return; }
            if (IsCloudFavorites && (_favoriteAccount != member || _favoriteSite != site))
            {
                BatchMessage = "账号或站点已变化，请退出多选并刷新收藏";
                return;
            }
        }
        var items = Items.Where(_selected.Contains).ToArray();
        if (items.Length == 0) return;
        _pendingBatch = new(action, items, site, member, slot, root, quality);
        BatchMessage = $"确认将选中的 {items.Length} 项{operation}？";
        NotifyBatchState();
    }

    [RelayCommand]
    private void CancelBatch()
    {
        if (_batchCancellation != null)
        {
            _batchCancellation.Cancel();
            BatchMessage = "正在停止，已提交的操作会保留";
            return;
        }
        _pendingBatch = null;
        BatchMessage = "";
        NotifyBatchState();
    }

    [RelayCommand]
    private async Task ConfirmBatchAsync()
    {
        if (_disposed || BatchBusy || _pendingBatch is not { } batch) return;
        using var cancel = new CancellationTokenSource();
        _batchCancellation = cancel;
        _pendingBatch = null;
        NotifyBatchState();
        var token = cancel.Token;
        var done = new HashSet<long>();
        var errors = new List<string>();
        int skipped = 0;
        BatchMessage = $"正在处理 {batch.Items.Length} 项…";
        try
        {
            if (batch.Action == BatchAction.Download)
            {
                var summaries = batch.Items.Select(i => i.Summary).ToArray();
                var result = await Task.Run(() => _services.Downloads.EnqueueBatch(summaries, batch.Quality,
                    token, expectedRoot: batch.Root), token);
                done.UnionWith(result.Added);
                done.UnionWith(result.Existing);
                skipped = result.Existing.Count;
                foreach (var failure in result.Failures) errors.Add($"#{failure.Key} · {failure.Value}");
            }
            else
            {
                bool local = batch.Action is BatchAction.SaveLocal or BatchAction.RemoveLocal;
                for (int index = 0; index < batch.Items.Length; index++)
                {
                    var item = batch.Items[index];
                    if (local && index > 0 && index % 64 == 0) await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (local)
                        {
                            SetLocalFavorite(item.Summary, batch.Action == BatchAction.SaveLocal);
                        }
                        else
                        {
                            if (batch.Site != _host.Site || batch.Member != _services.Online.Session.UserName ||
                                !_services.Online.IsSignedIn) throw new InvalidOperationException("账号或站点已变化，请刷新收藏");
                            BatchMessage = $"正在提交并核对 {index + 1} / {batch.Items.Length} · #{item.Gid}";
                            bool verified = await _services.Online.ChangeFavoriteGroupAsync(batch.Site, batch.Member,
                                item.Summary, batch.Slot, batch.Action == BatchAction.CopyCloud, token);
                            if (batch.Site != _host.Site || batch.Member != _services.Online.Session.UserName)
                                throw new InvalidOperationException("账号或站点已变化，请刷新核对收藏");
                            if (!verified)
                            {
                                errors.Add($"#{item.Gid} · 未确认目标分组，请刷新核实已有收藏");
                                continue;
                            }
                        }
                        done.Add(item.Gid);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or EhException or ArgumentException
                                               || ex is OperationCanceledException && !token.IsCancellationRequested)
                    {
                        errors.Add($"#{item.Gid} · {ex.Message}");
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { errors.Add(ex.Message); }
        finally
        {
            _batchCancellation = null;
            if (!_disposed)
            {
                ApplyBatchResult(batch, done);
                BatchErrors = string.Join(Environment.NewLine, errors);
                string prefix = token.IsCancellationRequested ? "已停止，请刷新核对在途请求。" : "";
                BatchMessage = $"{prefix}成功 {done.Count - skipped} 项 · 跳过 {skipped} 项 · 未完成 {batch.Items.Length - done.Count} 项";
                StatusText = BatchMessage;
                NotifyBatchState();
            }
        }
    }

    private void ApplyBatchResult(PendingBatch batch, HashSet<long> done)
    {
        if (done.Count == 0) return;
        if (batch.Action is BatchAction.SaveLocal or BatchAction.RemoveLocal)
        {
            _services.TrySaveProgress(out _);
            _host.RefreshFavoriteBadges(done);
        }
        else if (batch.Action != BatchAction.Download && batch.Site == _host.Site &&
                 batch.Member == _services.Online.Session.UserName)
        {
            _host.RefreshFavoriteBadges(done, batch.Action != BatchAction.RemoveCloud);
            // 写入后旧计数不再可靠，下一次读取收藏页再显示。
            _favoriteGroups = [];
            RefreshFavoriteNames();
        }

        bool remove = batch.Action is BatchAction.RemoveLocal or BatchAction.RemoveCloud ||
                      batch.Action == BatchAction.Move && _favoriteSlot >= 0;
        for (int index = Items.Count - 1; index >= 0; index--)
        {
            var item = Items[index];
            if (!done.Contains(item.Gid)) continue;
            _selected.Remove(item);
            item.SelectedForBatch = false;
            if (remove) Items.RemoveAt(index);
        }
        PageLabel = $"已加载 {Items.Count} 项";
        OnPropertyChanged(nameof(ShowEmpty));
    }
}
