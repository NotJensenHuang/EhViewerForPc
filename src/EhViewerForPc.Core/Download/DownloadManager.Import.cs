using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Core.Download;

public sealed partial class DownloadManager
{
    private readonly HashSet<Task> _imports = [];

    public async Task<DownloadTask> ImportComicAsync(string source, EhGalleryDetails? gallery, CancellationToken token)
    {
        Task<DownloadTask> operation;
        lock (_gate)
        {
            CheckEditable();
            if (_imports.Count != 0) throw new IOException("另一项导入尚未完成");
            var lease = AcquireArchiveWrite();
            var root = RootPath;
            var label = _settings.Download.DefaultLabel;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(_pageRetryStop.Token, token);
            operation = Task.Run(() =>
            {
                using (lease)
                using (linked) return ImportComic(source, root, label, gallery, linked.Token);
            });
            _imports.Add(operation);
        }
        try { return await operation.ConfigureAwait(false); }
        finally { lock (_gate) _imports.Remove(operation); }
    }

    private DownloadTask ImportComic(string source, string root, string label, EhGalleryDetails? details, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        if (PathIdentity.Comparer.Equals(root, _paths.BaseDirectory) || PathIdentity.IsDescendantOf(root, _paths.BaseDirectory))
            throw new IOException("请选择独立的下载目录");
        for (var cursor = new DirectoryInfo(root); cursor != null; cursor = cursor.Parent)
            if (cursor.Exists && (cursor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("下载目录不可经过链接");
        string key = Guid.NewGuid().ToString("N");
        string stage = Path.Combine(root, ".import-" + key);
        string title = details?.DisplayTitle ?? (Directory.Exists(source) ? new DirectoryInfo(source).Name : Path.GetFileNameWithoutExtension(source));
        long gid = details?.Gid ?? 0;
        string prefix = gid > 0 ? gid + "-" : "本地 ";
        string target = Path.Combine(root, SanitizeFolderName(prefix + title) + " (" + key[..8] + ")");
        if (Directory.Exists(stage)) throw new IOException("临时目录已存在");
        Directory.CreateDirectory(stage);
        try
        {
            ValidateRepairTarget(stage, root);
            var (pages, _) = ComicImport.CopyImages(source, stage, token);
            var task = new DownloadTask
            {
                TaskKey = key, Imported = true, Gid = gid, Site = details?.Site, Token = details?.Token ?? "",
                Title = title, Label = label, Category = details?.Category ?? "", FolderPath = target, DestinationRoot = root,
                PageCount = pages, DownloadedPages = pages, State = DownloadState.Completed, Message = "已导入",
                TotalBytes = FolderSize(stage),
            };
            if (gid > 0 && task.Token.Length > 0)
                File.WriteAllText(Path.Combine(stage, ".ehviewer"), BuildEhviewerHeader(task));
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                CheckEditable();
                if (!PathIdentity.Comparer.Equals(root, RootPath)) throw new IOException("下载目录已变化，请重试");
                Directory.Move(stage, target);
                _tasks.Insert(0, task);
                var record = new DownloadArchiveEntry
                {
                    Gid = gid, Title = title, Label = label, FolderPath = target, PageCount = pages, TotalBytes = task.TotalBytes,
                };
                _archive.Add(record);
                try { SaveChanges(); }
                catch
                {
                    _tasks.Remove(task);
                    _archive.Remove(record);
                    Directory.Move(target, stage);
                    throw;
                }
            }
            RaiseChanged();
            return task;
        }
        finally
        {
            // 只清理由本次导入创建的暂存区，不递归处理其他目录。
            if (Directory.Exists(stage) && (File.GetAttributes(stage) & FileAttributes.ReparsePoint) == 0)
            {
                foreach (var path in Directory.EnumerateFiles(stage)) File.Delete(path);
                Directory.Delete(stage);
            }
        }
    }
}
