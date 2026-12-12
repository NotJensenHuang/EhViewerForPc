using EhViewerForPc.Core.Imaging;
using EhViewerForPc.Core.Format;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Core.Download;

public sealed partial class DownloadManager
{
    /// <summary>只同步已解码的缓存页。沿用单页写入的互斥和退出等待，绝不替换用户文件。</summary>
    public async Task SaveReadPageAsync(EhGalleryDetails details, int page, bool original, int width, CancellationToken token)
    {
        if (page < 1 || page > details.Pages || details.Gid <= 0 || details.Token.Length == 0) return;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            PageRetryOperation operation;
            bool started = false;
            lock (_gate)
            {
                if (!_settings.Download.SaveReadPages || _disposed || _relocating) return;
                var task = _tasks.FirstOrDefault(t => t.Gid == details.Gid);
                bool added = task == null;
                var quality = original ? ImageQuality.Original : ImageQuality.Resampled;
                if (task == null)
                {
                    task = CreatePendingTask(details, null, quality, false);
                    task.ResampledWidth = width;
                    task.State = DownloadState.Paused;
                    task.Message = "阅读时保存，继续可下载剩余页面";
                    task.ReadingCopy = true;
                    if (Directory.Exists(task.FolderPath) || _archive.Any(a => PathIdentity.Comparer.Equals(a.FolderPath, task.FolderPath))) return;
                }
                if (!task.ReadingCopy || task.FillMissingOnly || task.State != DownloadState.Paused ||
                    task.Quality != quality || task.ResampledWidth != width || task.Token != details.Token ||
                    task.Site != details.Site || IsLocalCopyDeleting(task.FolderPath) ||
                    _running.Values.Any(w => FoldersOverlap(w.Download.FolderPath, task.FolderPath))) return;
                if (!_pageRetries.TryGetValue(task.FolderPath, out operation!))
                {
                    if (added)
                    {
                        _tasks.Add(task);
                        try { SaveChanges(); }
                        catch { _tasks.Remove(task); throw; }
                    }
                    // 使用负页号，显式重下同一页仍需独立执行。
                    operation = new(-page, Task.Run(() => CopyReadPageAsync(task, page, original, width, token)), new());
                    _pageRetries.Add(task.FolderPath, operation);
                    started = true;
                }
            }
            var result = await operation.Work.ConfigureAwait(false);
            if (!started && operation.Page != -page) continue;
            if (result.Error != null) throw result.Error;
            return;
        }
    }

    private async Task<PageRetryResult> CopyReadPageAsync(DownloadTask task, int page, bool original, int width, CancellationToken readerToken)
    {
        string folder = task.FolderPath;
        string scratch = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(readerToken, _pageRetryStop.Token);
        try
        {
            if (!_images.TryGetCachedPath(task.Gid, page, original, width, out string cached, out bool actual, task.Site))
                return new(null, null);
            stop.Token.ThrowIfCancellationRequested();
            if (!PathIdentity.IsDescendantOf(folder, task.DestinationRoot)) throw new IOException("无效的下载目标");
            for (DirectoryInfo? current = new(folder); current != null; current = current.Parent)
            {
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("下载目录不能经过链接或目录联接。");
                if (PathIdentity.Comparer.Equals(current.FullName, _paths.BaseDirectory))
                    throw new IOException("下载目录不能位于应用数据目录。");
            }
            Directory.CreateDirectory(folder);
            ValidateRepairTarget(folder, task.DestinationRoot);
            if (HasPageFile(folder, page)) return new(null, null);
            string extension = ImageSignature.DetectFile(cached) switch
            {
                ImageKind.Png => ".png", ImageKind.Gif => ".gif", ImageKind.Webp => ".webp", _ => ".jpg",
            };
            string destination = Path.Combine(folder, $"{page:D8}{extension}");
            await using (var source = File.OpenRead(cached))
            await using (var output = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await source.CopyToAsync(output, stop.Token).ConfigureAwait(false);
            if (!ImageSignature.IsValidFile(scratch)) throw new IOException("缓存页已损坏");
            if (_settings.Download.WriteEhviewerHeader && !File.Exists(Path.Combine(folder, ".ehviewer")))
            {
                using var header = new FileStream(Path.Combine(folder, ".ehviewer"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                header.Write(System.Text.Encoding.UTF8.GetBytes(BuildEhviewerHeader(task)));
            }
            ValidateRepairTarget(folder, task.DestinationRoot);
            bool complete;
            lock (_gate)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (!_tasks.Contains(task) || !_settings.Download.SaveReadPages || IsLocalCopyDeleting(folder)) return new(null, null);
                File.Move(scratch, destination);
                if (original && !actual && !task.ResampledPages.Contains(page)) task.ResampledPages.Add(page);
                task.DownloadedPages++;
                task.FailedPages.Remove(page);
                task.CorruptPages.Remove(page);
                complete = task.DownloadedPages >= task.PageCount;
                if (complete) MarkCompletedLocked(task, "阅读时已保存全部页面");
                else SaveChanges();
            }
            RaiseTask(task);
            if (complete) TaskCompleted?.Invoke(this, task);
            if (complete || task.DownloadedPages == 1) RaiseChanged();
            return new(destination, null);
        }
        catch (Exception ex) { return new(null, ex); }
        finally
        {
            try { File.Delete(scratch); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Invoke(ex.Message); }
            bool resume;
            lock (_gate)
            {
                _pageRetries.Remove(folder, out var operation);
                resume = operation?.ResumeQueue == true;
            }
            if (resume) SchedulePump();
        }
    }
}
