using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Download;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Format;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.ViewModels;

public sealed partial class QueueRow(DownloadTask task, DownloadsViewModel owner, double rating) : ObservableObject
{
    public DownloadTask Task { get; } = task;
    public string Title => Task.DisplayTitle;
    public double Rating { get; } = rating;
    public string Info => $"#{Task.Gid} · {Task.StateText} · {Task.ProgressText} · {Task.SizeText} · {Task.Label}";
    public string Folder => Task.FolderPath;
    public bool CanMove => !Task.IsFinished;
    internal void Refresh()
    {
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(CanMove));
    }
    [ObservableProperty] private bool _marked;
    partial void OnMarkedChanged(bool value) => owner.Mark(this, value);
    [RelayCommand] private void ChooseLabel() => owner.FilterLabel = Task.Label.Length > 0 ? Task.Label : "未分组";
    [RelayCommand] private void MoveUp() => owner.MoveRow(this, -1);
    [RelayCommand] private void MoveDown() => owner.MoveRow(this, 1);
    [RelayCommand] private Task ReadAsync() => owner.OpenManagedTaskAsync(Task);
}

public sealed record DownloadIssue(GalleryInfo Copy, string Reason)
{
    public override string ToString() => $"{Reason} · {Copy.FolderPath}";
}

public sealed partial class DownloadsViewModel
{
    public LocalCopyDeletionViewModel QueueDeletion => _library.Deletion;
    [ObservableProperty] private DownloadIssue[] _issues = [];
    [ObservableProperty] private DownloadIssue? _selectedIssue;

    [RelayCommand]
    private void CheckCopies()
    {
        if (_disposed || !QueueEnabled || !Managing) return;
        SelectedIssue = null;
        var root = RootPath;
        var issues = new List<DownloadIssue>();
        foreach (var work in _library.SnapshotAllWorks())
        foreach (var copy in work.Versions)
        {
            if (copy.IsQueuedDownload || !PathIdentity.IsDescendantOf(copy.FolderPath, root)) continue;
            var reason = copy.IsEmpty ? "没有页面" : copy.HasGidConflict ? "编号冲突" :
                copy.ZeroByteFiles > 0 || copy.CorruptPages > 0 ? "含损坏页" :
                copy.IsDuplicateGid || work.Versions.Count > 1 ? "存在其他版本" : null;
            if (reason != null) issues.Add(new(copy, reason));
        }
        Issues = issues.ToArray();
        QueueResult = $"下载根目录已入库的副本中有 {issues.Count} 项需核对。其他版本可能有不同画质，请核对路径。";
    }

    [RelayCommand]
    private void ReviewCopy()
    {
        if (_disposed || !QueueEnabled || !Managing || SelectedIssue is not { } issue) return;
        if (!PathIdentity.IsDescendantOf(issue.Copy.FolderPath, RootPath) ||
            _library.FindLocalCopy(issue.Copy.FolderPath) != issue.Copy)
        {
            QueueResult = "副本已变化，请重新检查";
            return;
        }
        QueueDeletion.Request(issue.Copy);
    }

    private readonly HashSet<DownloadTask> _markedTasks = [];
    private CancellationTokenSource? _importStop;
    [ObservableProperty] private bool _importingComic;
    [ObservableProperty] private string _importStatus = "";
    [RelayCommand] private void CancelImport() => _importStop?.Cancel();

    public async Task ImportComicAsync(string path)
    {
        if (_disposed || ImportingComic || !QueueEnabled) return;
        ImportingComic = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _importStop = stop;
        ImportStatus = "正在复制页面并检查文件…";
        try
        {
            var task = await _services.Downloads.ImportComicAsync(path, null, stop.Token);
            if (_disposed) return;
            ImportStatus = $"已导入 {task.PageCount} 页 · {task.DisplayTitle}";
            await OpenManagedTaskAsync(task);
        }
        catch (OperationCanceledException) { if (!_disposed) ImportStatus = "已取消导入"; }
        catch (Exception error) { if (!_disposed) ImportStatus = "无法导入：" + error.Message; }
        finally
        {
            _importStop = null;
            if (!_disposed) ImportingComic = false;
        }
    }
    private List<QueueRow> _matches = [];
    private int _offset;
    private DownloadTask[]? _confirmedTasks;
    private string? _pendingAction;
    private string _pendingLabel = "";
    private bool _refreshing;
    public event Action<string, string>? DefaultLabelChanged;
    public string[] QueueStates { get; } = ["全部状态", "等待中", "下载中", "已暂停", "已完成", "失败", "画廊不可用", "本地导入"];
    public string[] QueueSorts { get; } = ["队列顺序", "编号", "加入时间", "评分", "名称", "文件大小"];
    public string[] QueueCategories { get; } = ["全部分类", .. EhCategories.AllCategories.Select(EhCategories.GetDisplayName)];
    public string[] TimeoutChoices { get; } = ["跟随网络超时", "15 秒", "30 秒", "60 秒", "120 秒", "300 秒", "600 秒"];
    private static readonly int[] Timeouts = [0, 15, 30, 60, 120, 300, 600];
    [ObservableProperty] private bool _managing;
    [ObservableProperty] private bool _editingQueue;
    [ObservableProperty] private string _queueQuery = "";
    [ObservableProperty] private int _queueState;
    [ObservableProperty] private int _queueCategory;
    [ObservableProperty] private int _queueSort;
    [ObservableProperty] private bool _descending;
    [ObservableProperty] private string? _filterLabel = "全部分组";
    [ObservableProperty] private string _newLabel = "";
    [ObservableProperty] private string[] _queueLabels = ["全部分组", "未分组"];
    [ObservableProperty] private IReadOnlyList<QueueRow> _visibleQueue = [];
    [ObservableProperty] private string _queueResult = "";
    [ObservableProperty] private string _queueConfirm = "";
    [ObservableProperty] private bool _showQueueOptions;
    public bool ConfirmingQueue => _pendingAction != null;
    public bool QueueEnabled => !EditingQueue && !ConfirmingQueue;
    public string ManagementButton => Managing ? "返回下载" : "管理任务";
    public string QueueCount => $"{_matches.Count} 项 · 已选 {_markedTasks.Count}" +
        (Paginate ? $" · {_offset / 50 + 1}/{Math.Max(1, (_matches.Count + 49) / 50)} 页" : "");
    public bool Paginate
    {
        get => _services.Settings.Download.Paginate;
        set
        {
            if (value == Paginate) return;
            _services.Settings.Download.Paginate = value;
            SaveQueuePreference();
            _offset = 0;
            SetQueuePage();
            OnPropertyChanged();
        }
    }
    public bool ReverseOrder
    {
        get => _services.Settings.Download.ReverseOrder;
        set
        {
            if (value == ReverseOrder) return;
            _services.Settings.Download.ReverseOrder = value;
            SaveQueuePreference();
            OnPropertyChanged();
        }
    }
    public bool SaveReadPages
    {
        get => _services.Settings.Download.SaveReadPages;
        set
        {
            if (value == SaveReadPages) return;
            _services.Settings.Download.SaveReadPages = value;
            SaveQueuePreference();
            OnPropertyChanged();
        }
    }
    public int TimeoutIndex
    {
        get => Math.Max(0, Array.IndexOf(Timeouts, _services.Settings.Download.PageTimeoutSeconds));
        set
        {
            if (value < 0 || value >= Timeouts.Length || value == TimeoutIndex) return;
            _services.Settings.Download.PageTimeoutSeconds = Timeouts[value];
            SaveQueuePreference();
            OnPropertyChanged();
        }
    }

    private void SaveQueuePreference() => _services.TrySaveSettings(out _);
    partial void OnEditingQueueChanged(bool value) => OnPropertyChanged(nameof(QueueEnabled));
    partial void OnQueueStateChanged(int value) => ApplyQueueQuery();
    partial void OnQueueCategoryChanged(int value) => ApplyQueueQuery();
    partial void OnQueueSortChanged(int value) => ApplyQueueQuery();
    partial void OnDescendingChanged(bool value) => ApplyQueueQuery();
    partial void OnFilterLabelChanged(string? value) { if (value != null) ApplyQueueQuery(); }

    [RelayCommand]
    private void ToggleManagement()
    {
        if (_disposed || !QueueEnabled) return;
        Managing = !Managing;
        OnPropertyChanged(nameof(ManagementButton));
        _markedTasks.Clear();
        QueueResult = "";
        if (Managing) ApplyQueueQuery();
        else
        {
            _matches = [];
            VisibleQueue = [];
            SelectedIssue = null;
            Issues = [];
        }
    }

    [RelayCommand] private void ToggleQueueOptions() => ShowQueueOptions = !ShowQueueOptions;
    [RelayCommand]
    private void ApplyQueueQuery()
    {
        if (!Managing || _refreshing || !QueueEnabled) return;
        _offset = 0;
        RefreshManagedQueue();
    }

    private void RefreshManagedQueue()
    {
        if (!Managing || _disposed || _refreshing || !QueueEnabled) return;
        _refreshing = true;
        try
        {
            var labels = new[] { "全部分组", "未分组" }.Concat(_services.Downloads.GetLabels()).ToArray();
            string? current = FilterLabel;
            if (!QueueLabels.SequenceEqual(labels)) QueueLabels = labels;
            FilterLabel = current != null && labels.Contains(current) ? current : labels[0];
            var words = QueueQuery.Split([' ', '，', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var list = new List<QueueRow>();
            foreach (var task in _services.Downloads.Tasks)
            {
                if (QueueState is >= 1 and <= 5 && (int)task.State != QueueState - 1 ||
                    QueueState == 6 && !task.GalleryUnavailable || QueueState == 7 && !task.Imported) continue;
                if (FilterLabel != labels[0] && !string.Equals(task.Label, FilterLabel == labels[1] ? "" : FilterLabel, StringComparison.OrdinalIgnoreCase)) continue;
                var meta = QueueCategory > 0 || words.Length > 0 || QueueSort == 3
                    ? _services.Works.Get(task.Gid.ToString())?.Metadata : null;
                if (QueueCategory > 0 && EhCategories.Parse(task.Category.Length == 0 ? meta?.Category ?? "" : task.Category)
                        != EhCategories.AllCategories[QueueCategory - 1]) continue;
                if (!words.All(q => task.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    task.Gid.ToString().Contains(q, StringComparison.Ordinal) || task.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    meta?.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)) == true)) continue;
                list.Add(new(task, this, meta?.Rating ?? 0) { Marked = _markedTasks.Contains(task) });
            }
            _markedTasks.IntersectWith(list.Select(row => row.Task));
            _matches = QueueSort switch
            {
                1 => list.OrderBy(r => r.Task.Gid).ToList(),
                2 => list.OrderBy(r => r.Task.AddedUtc, StringComparer.Ordinal).ToList(),
                3 => list.OrderBy(r => r.Rating).ToList(),
                4 => list.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
                5 => list.OrderBy(r => r.Task.TotalBytes).ToList(),
                _ => list,
            };
            if (Descending) _matches.Reverse();
            SetQueuePage();
        }
        finally { _refreshing = false; }
    }

    private void SetQueuePage()
    {
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _matches.Count - 1) / 50 * 50);
        VisibleQueue = Paginate ? _matches.Skip(_offset).Take(50).ToArray() : _matches;
        OnPropertyChanged(nameof(QueueCount));
    }
    [RelayCommand] private void PreviousQueuePage() { _offset -= 50; SetQueuePage(); }
    [RelayCommand] private void NextQueuePage() { _offset += 50; SetQueuePage(); }
    internal void Mark(QueueRow row, bool value)
    {
        if (_refreshing || !QueueEnabled || _disposed) return;
        if (value) _markedTasks.Add(row.Task);
        else _markedTasks.Remove(row.Task);
        OnPropertyChanged(nameof(QueueCount));
    }

    [RelayCommand]
    private void SelectQueue()
    {
        if (!QueueEnabled) return;
        bool select = _markedTasks.Count != _matches.Count;
        _refreshing = true;
        _markedTasks.Clear();
        foreach (var row in _matches)
        {
            if (select) _markedTasks.Add(row.Task);
            row.Marked = select;
        }
        _refreshing = false;
        OnPropertyChanged(nameof(QueueCount));
    }

    [RelayCommand]
    private void RandomQueue()
    {
        var readable = _matches.Where(r => r.Task.DownloadedPages > 0).ToArray();
        if (readable.Length == 0) { QueueResult = "筛选结果中没有可阅读的下载"; return; }
        readable[Random.Shared.Next(readable.Length)].ReadCommand.Execute(null);
    }

    internal Task OpenManagedTaskAsync(DownloadTask task) => ReadTaskAsync(new(task, this));

    internal void MoveRow(QueueRow row, int delta)
    {
        int index = _matches.IndexOf(row);
        if (index < 0 || index + delta < 0 || index + delta >= _matches.Count) return;
        MoveTo(row, _matches[index + delta]);
    }

    internal void MoveTo(QueueRow row, QueueRow anchor)
    {
        if (row == anchor || !QueueEnabled || _disposed || !_matches.Contains(row) || !_matches.Contains(anchor)) return;
        if (QueueSort != 0 || Descending) { QueueResult = "请使用队列顺序并关闭倒序后调整位置"; return; }
        var edit = _matches.IndexOf(row) < _matches.IndexOf(anchor) ? QueueEdit.MoveAfter : QueueEdit.MoveBefore;
        _ = RunQueueAsync(() => _services.Downloads.EditQueue([row.Task], edit, anchor: anchor.Task));
    }

    [RelayCommand]
    private async Task EditQueueAsync(string? action)
    {
        if (!QueueEnabled || _disposed || !Managing || action == null) return;
        string label = FilterLabel ?? "";
        bool group = QueueLabels.Skip(2).Contains(label);
        if (action is "Rename" or "DeleteLabel" && !group) { QueueResult = "请先选择要管理的分组"; return; }
        if (action == "Create" || action == "Rename")
        {
            string next = NewLabel.Trim();
            if (next is "" or "全部分组" or "未分组") { QueueResult = "请输入有效分组名"; return; }
            await ChangeLabelAsync(action == "Create" ? null : label, next);
            return;
        }
        if (action == "Restore")
        {
            string root = RootPath;
            var token = _lifetime.Token;
            await RunQueueAsync(() => _services.Downloads.RestoreFromRoot(root, token));
            return;
        }
        var tasks = _matches.Where(row => row.Marked).Select(row => row.Task).ToArray();
        if (action == "ResetAll") tasks = _services.Downloads.Tasks.ToArray();
        if (tasks.Length == 0 && action is not "DeleteLabel" and not "ResetAll") { QueueResult = "请先勾选任务"; return; }
        if (action is "Remove" or "DeleteLabel" or "ResetAll")
        {
            _pendingAction = action;
            _confirmedTasks = tasks;
            _pendingLabel = label;
            QueueConfirm = action switch
            {
                "DeleteLabel" => $"删除分组“{label}”？组内任务改为未分组，所有文件保留。",
                "ResetAll" => "重置全部下载及已完成记录的阅读进度？包括未显示的作品和同一作品的在线进度。保留收藏和文件。",
                _ => $"移除选中的 {tasks.Length} 个未完成任务？停止相关下载并保留文件。",
            };
            NotifyQueueConfirmation();
            return;
        }
        if (action == "SetLabel" && NewLabel.Trim().Length != 0 && !QueueLabels.Skip(2).Contains(NewLabel.Trim()))
        { QueueResult = "请输入已有分组名，留空可移出分组"; return; }
        if (!Enum.TryParse<QueueEdit>(action, out var edit)) return;
        string target = NewLabel.Trim();
        await RunQueueAsync(() => _services.Downloads.EditQueue(tasks, edit, target));
    }

    private async Task ChangeLabelAsync(string? previous, string next)
    {
        bool success = await RunQueueAsync(() =>
        {
            _services.Downloads.EditLabel(previous, next);
            return new(1, []);
        });
        if (!success || _disposed) return;
        if (previous != null && previous.Equals(_services.Settings.Download.DefaultLabel, StringComparison.OrdinalIgnoreCase))
        {
            _services.Settings.Download.DefaultLabel = next;
            DefaultLabelChanged?.Invoke(previous, next);
            SaveQueuePreference();
        }
        NewLabel = "";
        RefreshManagedQueue();
        FilterLabel = next.Length == 0 ? "全部分组" : next;
    }

    private void NotifyQueueConfirmation()
    {
        OnPropertyChanged(nameof(ConfirmingQueue));
        OnPropertyChanged(nameof(QueueEnabled));
    }

    [RelayCommand]
    private void CancelQueue()
    {
        _pendingAction = null;
        _confirmedTasks = null;
        NotifyQueueConfirmation();
        RefreshManagedQueue();
    }

    [RelayCommand]
    private async Task ConfirmQueueAsync()
    {
        if (_disposed || EditingQueue || _confirmedTasks is not { } tasks) return;
        var action = _pendingAction;
        var label = _pendingLabel;
        CancelQueue();
        if (action == "DeleteLabel") await ChangeLabelAsync(label, "");
        if (action == "Remove") await RunQueueAsync(() => _services.Downloads.EditQueue(tasks, QueueEdit.Remove));
        if (action == "ResetAll")
        {
            static string WorkId(long gid, string path) => gid > 0 ? gid.ToString() : "dir@" + StableIdFactory.PathHash(path);
            var ids = tasks.Select(t => WorkId(t.Gid, t.FolderPath)).Concat(_services.Downloads.Archive.Select(t => WorkId(t.Gid, t.FolderPath))).ToHashSet();
            foreach (string id in ids) _services.Progress.ResetReading(id);
            _services.TrySaveProgress(out _);
            _library.RefreshAllProgress();
            QueueResult = $"已重置 {ids.Count} 部作品的阅读进度";
        }
    }

    private async Task<bool> RunQueueAsync(Func<QueueEditResult> edit)
    {
        EditingQueue = true;
        QueueResult = "正在处理…";
        try
        {
            var result = await Task.Run(edit);
            if (_disposed) return false;
            QueueResult = $"已处理 {result.Changed} 项 · 跳过 {result.Failures.Count} 项" +
                (result.Failures.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, result.Failures));
            return true;
        }
        catch (Exception error)
        {
            if (!_disposed) QueueResult = error.Message;
            return false;
        }
        finally
        {
            if (!_disposed) { EditingQueue = false; RefreshManagedQueue(); }
        }
    }
}
