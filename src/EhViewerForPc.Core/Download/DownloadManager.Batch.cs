using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Core.Download;

public sealed record DownloadBatchResult(IReadOnlyList<long> Added, IReadOnlyList<long> Existing,
    IReadOnlyDictionary<long, string> Failures);

public sealed partial class DownloadManager
{
    /// <summary>同一批只保存一次队列。保留现有任务的状态，特别是用户暂停和画廊不可用标记。</summary>
    public DownloadBatchResult EnqueueBatch(IReadOnlyList<EhGallerySummary> selection, ImageQuality quality,
        CancellationToken token, bool startImmediately = true, string? expectedRoot = null)
    {
        var additions = new List<DownloadTask>();
        var existing = new List<long>();
        var failures = new Dictionary<long, string>();
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_relocating) throw new IOException("下载目录正在迁移");
            if (expectedRoot != null && !PathIdentity.Comparer.Equals(expectedRoot, RootPath))
                throw new IOException("下载目录已变化，请重新确认");
            var known = _tasks.Select(task => task.Gid).ToHashSet();
            var seen = new HashSet<long>();
            foreach (var summary in selection)
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(summary.Gid)) continue;
                if (known.Contains(summary.Gid))
                {
                    existing.Add(summary.Gid);
                    continue;
                }
                if (summary.Gid <= 0 || string.IsNullOrWhiteSpace(summary.Token))
                {
                    failures[summary.Gid] = "缺少画廊标识或令牌";
                    continue;
                }
                try
                {
                    additions.Add(CreatePendingTask(EhGalleryDetails.ForDownload(summary), null, quality, true));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    failures[summary.Gid] = error.Message;
                }
            }
            if (additions.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                _tasks.InsertRange(0, additions);
                try
                {
                    if (!SaveLocked()) throw new IOException("无法保存下载队列");
                }
                catch
                {
                    _tasks.RemoveRange(0, additions.Count);
                    throw;
                }
            }
        }

        if (additions.Count > 0)
        {
            RaiseChanged();
            foreach (var task in additions) RaiseTask(task);
            if (startImmediately) SchedulePump();
        }
        return new(additions.Select(t => t.Gid).ToArray(), existing, failures);
    }
}
