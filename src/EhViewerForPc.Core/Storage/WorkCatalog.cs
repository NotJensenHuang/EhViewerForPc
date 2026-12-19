using EhViewerForPc.Core.Models;

namespace EhViewerForPc.Core.Storage;

public sealed class WorkCatalog
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly DeferredSaveQueue _writes;
    private readonly Dictionary<string, WorkRecord> _works;

    public event Action<string>? LanguageChanged;

    public WorkCatalog(AppPaths paths, DeferredSaveQueue writes)
    {
        _path = Path.Combine(paths.BaseDirectory, "works.json");
        _writes = writes;
        _works = JsonFileStore.LoadOrDefault(_path, StorageJsonContext.Default.WorkCatalogFile,
            () => new WorkCatalogFile(), out _).Works;
    }

    public WorkRecord? Get(string id)
    {
        lock (_gate) return _works.GetValueOrDefault(id)?.Clone();
    }

    public string? GetLanguage(string id)
    {
        lock (_gate) return _works.GetValueOrDefault(id)?.Metadata?.Language;
    }

    public void MoveIdentity(string previous, string current)
    {
        if (previous == current) return;
        lock (_gate)
        {
            if (!_works.Remove(previous, out var work)) return;
            work.WorkId = current;
            _works[current] = work;
        }
        _writes.Schedule("works", Save);
    }

    public void CopyGalleryTags(Dictionary<long, string[]> destination)
    {
        lock (_gate)
        {
            foreach (var work in _works.Values)
                if (work.Gid is > 0 && work.Metadata?.Tags is { Length: > 0 } tags)
                    destination[work.Gid.Value] = (string[])tags.Clone();
        }
    }

    public void FillMissingTags(IReadOnlyDictionary<long, string[]> incoming)
    {
        bool changed = false;
        lock (_gate)
        {
            foreach (var (gid, tags) in incoming)
            {
                var id = gid.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!_works.TryGetValue(id, out var work))
                    _works[id] = work = new WorkRecord { WorkId = id, Gid = gid };
                work.Metadata ??= new GalleryMetadata();
                if (work.Metadata.Tags.Length > 0) continue;
                work.Metadata.Tags = (string[])tags.Clone();
                // 备份标签仅按 GID 匹配，不含副本令牌。
                if (Array.Exists(tags, static tag => tag.StartsWith("language:", StringComparison.OrdinalIgnoreCase)))
                    work.Metadata.LanguageUnverified = true;
                changed = true;
            }
        }
        if (changed) _writes.Schedule("works", Save);
    }

    public void Upsert(WorkRecord work)
    {
        bool languageChanged;
        lock (_gate)
        {
            if (_works.TryGetValue(work.WorkId, out var previous))
            {
                if (string.IsNullOrEmpty(work.Token)) work.Token = previous.Token;
                work.OriginSite ??= previous.OriginSite;
                if (string.IsNullOrEmpty(work.ThumbnailUrl)) work.ThumbnailUrl = previous.ThumbnailUrl;
                if (work.Metadata is null && previous.Metadata is { } metadata)
                {
                    // 保留历史与收藏使用的新令牌，但不能把旧标签作为新副本的语言凭证。
                    work.Metadata = metadata.Clone();
                    if (work.Token != previous.Token) work.Metadata.MarkLanguageUnverified();
                }
            }
            languageChanged = !string.Equals(previous?.Metadata?.Language ?? string.Empty,
                work.Metadata?.Language ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            _works[work.WorkId] = work.Clone();
        }
        _writes.Schedule("works", Save);
        if (languageChanged) LanguageChanged?.Invoke(work.WorkId);
    }

    private void Save()
    {
        WorkCatalogFile snapshot;
        lock (_gate) snapshot = new() { Works = _works.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal) };
        JsonFileStore.Save(_path, snapshot, StorageJsonContext.Default.WorkCatalogFile, out _);
    }
}
