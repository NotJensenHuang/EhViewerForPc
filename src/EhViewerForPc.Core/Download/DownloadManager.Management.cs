using EhViewerForPc.Core.Scanning;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Core.Download;

public enum QueueEdit { Pause, Resume, Remove, SetLabel, MoveBefore, MoveAfter }

public sealed record QueueEditResult(int Changed, IReadOnlyList<string> Failures);

public sealed partial class DownloadManager
{
    private readonly HashSet<string> _labels = new(StringComparer.OrdinalIgnoreCase);

    public string[] GetLabels()
    {
        lock (_gate)
        {
            return _labels.Concat(_tasks.Select(t => t.Label)).Concat(_archive.Select(a => a.Label))
                .Append(_settings.Download.DefaultLabel).Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    private void CheckEditable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_relocating) throw new IOException("下载目录正在迁移，请稍后操作");
    }

    // 分组只修改队列元数据，不得改变已入队任务的目标目录。
    public void EditLabel(string? previous, string next)
    {
        next = next.Trim();
        if (next.Length > 80 || next.Any(char.IsControl) || previous == null && next.Length == 0)
            throw new ArgumentException("请输入 1 至 80 个字符的分组名");
        lock (_gate)
        {
            CheckEditable();
            var names = GetLabels();
            if (previous != null && !names.Contains(previous, StringComparer.OrdinalIgnoreCase))
                throw new IOException("分组已变化，请刷新");
            if (next.Length > 0 && !string.Equals(previous, next, StringComparison.OrdinalIgnoreCase)
                && names.Contains(next, StringComparer.OrdinalIgnoreCase)) throw new IOException("已有同名分组");
            var tasks = _tasks.Where(t => previous != null && previous.Equals(t.Label, StringComparison.OrdinalIgnoreCase)).ToArray();
            var records = _archive.Where(t => previous != null && previous.Equals(t.Label, StringComparison.OrdinalIgnoreCase)).ToArray();
            bool removed = previous != null && _labels.Remove(previous);
            if (next.Length > 0) _labels.Add(next);
            foreach (var t in tasks) t.Label = next;
            foreach (var t in records) t.Label = next;
            try { SaveChanges(); }
            catch
            {
                _labels.Remove(next);
                if (removed) _labels.Add(previous!);
                foreach (var t in tasks) t.Label = previous!;
                foreach (var t in records) t.Label = previous!;
                throw;
            }
        }
        RaiseChanged();
    }

    private void SaveChanges()
    {
        if (!SaveLocked()) throw new IOException("下载队列保存失败，已还原此次更改");
    }

    private sealed record PriorState(DownloadTask Task, DownloadState State, string Message,
        bool Unavailable, string Label, List<int> FailedPages);

    /// <summary>按任务实例而非 GID 操作，防止命中另一副本或迟到的同号任务。先持久化，成功后才取消写入。</summary>
    public QueueEditResult EditQueue(IReadOnlyList<DownloadTask> selected, QueueEdit edit, string label = "",
        DownloadTask? anchor = null)
    {
        var errors = new List<string>();
        var changes = new List<PriorState>();
        lock (_gate)
        {
            CheckEditable();
            if (edit == QueueEdit.SetLabel && label.Length > 0 && !GetLabels().Contains(label, StringComparer.OrdinalIgnoreCase))
                throw new IOException("请先新建或选择目标分组");
            var known = _tasks.ToHashSet();
            bool reorder = edit is QueueEdit.MoveBefore or QueueEdit.MoveAfter;
            if (reorder && (anchor == null || !known.Contains(anchor) || selected.Contains(anchor)))
                throw new IOException("请选择有效的目标位置");
            var order = reorder || edit == QueueEdit.Remove ? _tasks.ToArray() : null;
            var previousArchive = new Dictionary<DownloadArchiveEntry, string>();
            try
            {
                foreach (var task in selected.Distinct())
                {
                    string? reason = !known.Contains(task) ? "任务已移除" :
                        task.IsFinished && edit != QueueEdit.SetLabel ? "任务已完成" :
                        edit == QueueEdit.Resume && IsLocalCopyDeleting(task.FolderPath) ? "副本正在删除" :
                        edit == QueueEdit.Pause && task.State is not (DownloadState.Pending or DownloadState.Running) ? "无需暂停" :
                        edit == QueueEdit.Resume && task.State is not (DownloadState.Paused or DownloadState.Failed) ? "无需启动" : null;
                    if (reason != null) { errors.Add($"#{task.Gid} {task.DisplayTitle} · {reason}"); continue; }
                    changes.Add(new(task, task.State, task.Message, task.GalleryUnavailable, task.Label, task.FailedPages));
                    switch (edit)
                    {
                        case QueueEdit.Pause:
                            task.State = DownloadState.Paused;
                            task.Message = "已暂停";
                            break;
                        case QueueEdit.Resume:
                            task.State = DownloadState.Pending;
                            task.Message = "等待中";
                            task.GalleryUnavailable = false;
                            task.FailedPages = [];
                            break;
                        case QueueEdit.SetLabel:
                            task.Label = label;
                            break;
                    }
                }
                if (changes.Count == 0) return new(0, errors);
                if (order != null)
                {
                    var moved = changes.Select(c => c.Task).ToHashSet();
                    _tasks.RemoveAll(moved.Contains);
                    if (reorder) _tasks.InsertRange(_tasks.IndexOf(anchor!) + (edit == QueueEdit.MoveAfter ? 1 : 0),
                        order.Where(moved.Contains));
                }
                if (edit == QueueEdit.SetLabel)
                {
                    var paths = changes.Select(c => c.Task.FolderPath).ToHashSet(PathIdentity.Comparer);
                    foreach (var item in _archive.Where(item => paths.Contains(item.FolderPath)))
                    {
                        previousArchive.Add(item, item.Label);
                        item.Label = label;
                    }
                }
                SaveChanges();
            }
            catch
            {
                if (order != null) { _tasks.Clear(); _tasks.AddRange(order); }
                foreach (var old in changes)
                {
                    old.Task.State = old.State;
                    old.Task.Message = old.Message;
                    old.Task.GalleryUnavailable = old.Unavailable;
                    old.Task.Label = old.Label;
                    old.Task.FailedPages = old.FailedPages;
                }
                foreach (var pair in previousArchive) pair.Key.Label = pair.Value;
                throw;
            }
            if (edit is QueueEdit.Pause or QueueEdit.Remove)
                foreach (var change in changes) _cancellations.GetValueOrDefault(change.Task.Id)?.Cancel();
        }
        RaiseChanged();
        if (edit == QueueEdit.Resume) SchedulePump();
        return new(changes.Count, errors);
    }

    /// <summary>只读扫描下载根，恢复的缺页任务默认为暂停，只有显式继续才会补页。</summary>
    public QueueEditResult RestoreFromRoot(string expectedRoot, CancellationToken token)
    {
        lock (_gate) CheckEditable();
        var scan = new LibraryScanner().Scan(expectedRoot, null, forceRefresh: true, cancellationToken: token, validatePages: true);
        var errors = new List<string>();
        var found = new List<DownloadTask>();
        foreach (var gallery in scan.Galleries)
        {
            token.ThrowIfCancellationRequested();
            if (gallery.Gid is not > 0 || gallery.HasGidConflict || gallery.Token.Length == 0 || gallery.HasNaturalPageNames)
            {
                errors.Add($"{gallery.FolderName} · 缺少可靠的站点标识或原始页号");
                continue;
            }
            try
            {
                ValidateRepairTarget(gallery.FolderPath, expectedRoot);
                string parent = Path.GetRelativePath(expectedRoot, Path.GetDirectoryName(gallery.FolderPath)!);
                bool complete = gallery.ExpectedPages is > 0 && !gallery.IsIncomplete && gallery.PageCount >= gallery.ExpectedPages;
                found.Add(new()
                {
                    TaskKey = Guid.NewGuid().ToString("N"), Gid = gallery.Gid.Value, Token = gallery.Token,
                    FolderPath = gallery.FolderPath, DestinationRoot = expectedRoot, Label = parent == "." ? "" : parent,
                    Imported = true, FillMissingOnly = true, Title = gallery.DisplayTitle,
                    PageCount = gallery.ExpectedPages ?? gallery.MaxPageNumber, DownloadedPages = gallery.PageCount,
                    State = complete ? DownloadState.Completed : DownloadState.Paused,
                    Message = complete ? "已从本地恢复" : "已恢复，继续时将核实缺页",
                    Quality = _settings.ImageQuality, ResampledWidth = _settings.ResampledWidth,
                    TotalBytes = FolderSize(gallery.FolderPath),
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{gallery.FolderName} · {ex.Message}"); }
        }
        lock (_gate)
        {
            CheckEditable();
            token.ThrowIfCancellationRequested();
            if (!PathIdentity.Comparer.Equals(expectedRoot, RootPath)) throw new IOException("下载目录已变化，请重新扫描");
            var known = _tasks.Select(t => t.FolderPath).Concat(_archive.Select(a => a.FolderPath)).ToHashSet(PathIdentity.Comparer);
            found.RemoveAll(task => !known.Add(task.FolderPath) || IsLocalCopyDeleting(task.FolderPath));
            if (found.Count == 0) return new(0, errors);
            int start = _archive.Count;
            _tasks.AddRange(found);
            try
            {
                foreach (var task in found.Where(t => t.IsFinished))
                    _archive.Add(new() { Gid = task.Gid, Title = task.Title, Label = task.Label, FolderPath = task.FolderPath,
                        PageCount = task.PageCount, TotalBytes = task.TotalBytes });
                SaveChanges();
            }
            catch
            {
                _tasks.RemoveRange(_tasks.Count - found.Count, found.Count);
                _archive.RemoveRange(start, _archive.Count - start);
                throw;
            }
        }
        RaiseChanged();
        return new(found.Count, errors);
    }
}
