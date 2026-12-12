using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Core.Download;

public sealed partial class DownloadManager
{
    public void CopyBackupEntries(MobileBackup backup)
    {
        lock (_gate)
        {
            backup.Labels.AddRange(GetLabels());
            var seen = new HashSet<long>();
            foreach (var task in _tasks)
            {
                if (task.Gid <= 0 || !MobileBackup.IsToken(task.Token)) { backup.Skipped++; continue; }
                if (!seen.Add(task.Gid)) continue;
                var gallery = new EhGallerySummary
                {
                    Gid = task.Gid, Token = task.Token, Title = task.Title, Category = task.Category,
                    ThumbUrl = MobileBackup.Thumbnail(task.ThumbUrl), Pages = task.PageCount,
                };
                DateTimeOffset.TryParse(task.AddedUtc, out var added);
                backup.Downloads.Add(new(gallery, Math.Max(0, added.ToUnixTimeMilliseconds()),
                    Label: task.Label, DirectoryName: Path.GetFileName(task.FolderPath), Finished: task.IsFinished));
            }
        }
    }

    // 只接收目录末级名称，不接管已有文件夹，也不把手机路径当作本地路径。
    public (int Tasks, int Labels) RestorePaused(MobileBackup backup, string expectedRoot, CancellationToken token)
    {
        var additions = new List<DownloadTask>();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            CheckEditable();
            if (!PathIdentity.Comparer.Equals(expectedRoot, RootPath)) throw new IOException("下载目录已更改");
            var known = _tasks.Select(t => t.Gid).ToHashSet();
            var folders = _tasks.Select(t => t.FolderPath).ToHashSet(PathIdentity.Comparer);
            foreach (var row in backup.Downloads)
            {
                token.ThrowIfCancellationRequested();
                var g = row.Gallery;
                if (g.Gid <= 0 || !MobileBackup.IsToken(g.Token) || !known.Add(g.Gid)) continue;
                var task = CreatePendingTask(EhGalleryDetails.ForDownload(g), "", null, true);
                task.Label = MobileBackup.IsLabel(row.Label) ? row.Label : "";
                task.State = DownloadState.Paused;
                task.Message = "从备份导入，已暂停";
                task.AddedUtc = DateTimeOffset.FromUnixTimeMilliseconds(row.Time).UtcDateTime.ToString("O");
                string name = row.DirectoryName;
                if (MobileBackup.IsDirectoryName(name) && name.StartsWith(g.Gid + "-", StringComparison.Ordinal))
                    task.FolderPath = Path.Combine(RootPath, name);
                if (Path.Exists(task.FolderPath) || !folders.Add(task.FolderPath))
                    task.FolderPath = Path.Combine(RootPath, $"{g.Gid}-import-{Guid.NewGuid():N}");
                additions.Add(task);
            }

            foreach (var name in backup.Labels)
                if (name.Length > 0 && MobileBackup.IsLabel(name) && !_labels.Contains(name)) labels.Add(name);
            if (additions.Count == 0 && labels.Count == 0) return (0, 0);
            token.ThrowIfCancellationRequested();
            _tasks.AddRange(additions);
            _labels.UnionWith(labels);
            try { SaveChanges(); }
            catch
            {
                _tasks.RemoveRange(_tasks.Count - additions.Count, additions.Count);
                _labels.ExceptWith(labels);
                throw;
            }
        }
        RaiseChanged();
        return (additions.Count, labels.Count);
    }
}
