using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Storage;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed partial class SettingsViewModel
{
    [ObservableProperty] private string _indexError = "";
    internal event Func<Task>? SourcesChanged;

    private bool ValidateIndexDirectory(string configured)
    {
        var settings = _services.Settings;
        IEnumerable<LibrarySource> sources = settings.Sources;
        // 注册请求可能还在等待目录创建，不能把这段时间内的索引路径编辑提交到同一目录。
        if (settings.Download.AddAsSource)
        {
            string root = AppSettings.NormalizeRoot(_services.Downloads.RootPath);
            if (!settings.Sources.Any(s => PathIdentity.Comparer.Equals(s.RootPath, root)))
                sources = sources.Append(new LibrarySource { RootPath = root });
        }
        IndexError = _services.CheckIndexDirectory(configured, sources) ?? "";
        return IndexError.Length == 0;
    }

    private bool CanRegisterDownloadDirectory(string path)
    {
        if (_services.CheckSourceRegistration(path) is not { } error) return true;
        DownloadStatus = "无法注册下载目录：" + error;
        return false;
    }

    private void CommitIndexDirectory()
    {
        _services.Settings.ImageSearch.StorageDirectory = ImageSearchDirectory.Trim();
        _imageDirectoryEdited = false;
    }

    private bool IndexIncludes(LibrarySource source)
    {
        var ids = _services.Settings.ImageSearch.SourceIds;
        return ids.Count == 0 || ids.Contains(source.Id);
    }

    private void AddSourceRow(LibrarySource source)
    {
        var row = new SourceRowViewModel(source) { IndexImages = IndexIncludes(source) };
        row.PropertyChanged += OnSourceChanged;
        Sources.Add(row);
    }

    private void RefreshSourceRows()
    {
        var sources = _services.Settings.Sources;
        foreach (var row in Sources.Where(row => !sources.Any(s => s.Id == row.Source.Id)).ToArray())
        {
            row.PropertyChanged -= OnSourceChanged;
            Sources.Remove(row);
        }
        foreach (var source in sources)
        {
            var row = Sources.FirstOrDefault(r => r.Source.Id == source.Id);
            if (row is null) AddSourceRow(source);
            else
            {
                row.PropertyChanged -= OnSourceChanged;
                row.UpdateSource(source);
                row.Enabled = source.Enabled;
                row.IndexImages = IndexIncludes(source);
                row.PropertyChanged += OnSourceChanged;
            }
        }
        OnPropertyChanged(nameof(HasSources));
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_refreshing || sender is not SourceRowViewModel row) return;
        var settings = _services.Settings;
        if (args.PropertyName == nameof(row.Enabled))
        {
            var current = settings.Sources.FirstOrDefault(s => s.Id == row.Source.Id);
            if (current is null || current.Enabled == row.Enabled) return;
            current.Enabled = row.Enabled;
            if (!row.Enabled) StopRegisteringDownloadSource(current);
            _services.TrySaveSettings(out _);
            _ = ReloadSourcesAsync();
        }
        else if (args.PropertyName == nameof(row.IndexImages))
        {
            // 空列表在持久化格式中表示全部来源，不能把取消最后一项解释为全选。
            var selected = settings.Sources.Where(s => s.Id == row.Source.Id ? row.IndexImages : IndexIncludes(s))
                .Select(s => s.Id).ToList();
            if (selected.Count == 0)
            {
                IndexError = "请至少保留一个图片检索数据源，或关闭以图搜图。";
                row.PropertyChanged -= OnSourceChanged;
                row.IndexImages = true;
                row.PropertyChanged += OnSourceChanged;
                return;
            }
            if (!_imageDirectoryEdited) IndexError = "";
            settings.ImageSearch.SourceIds = selected.Count == settings.Sources.Count ? [] : selected;
            _services.TrySaveSettings(out _);
        }
    }

    public void AddSource(string path, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(path) || _accountLifetime.IsCancellationRequested || IsSaving) return;
        var settings = _services.Settings;
        string full = AppSettings.NormalizeRoot(path);
        IndexError = _services.CheckSourceRegistration(full) ?? "";
        if (IndexError.Length > 0) return;
        bool exists = settings.Sources.Any(s => s.Enabled && PathIdentity.Comparer.Equals(s.RootPath, full));
        if (!exists)
        {
            settings.AddSource(full, name);
            _services.TrySaveSettings(out _);
        }
        RefreshSourceRows();
        if (!exists) _ = ReloadSourcesAsync();
    }

    public void RemoveSource(SourceRowViewModel row)
    {
        if (row is null || !Sources.Contains(row) || IsSaving) return;
        var settings = _services.Settings;
        StopRegisteringDownloadSource(row.Source);
        settings.RemoveSource(row.Source.Id);
        if (settings.ImageSearch.SourceIds.Remove(row.Source.Id) && settings.ImageSearch.SourceIds.Count == 0 && settings.Sources.Count > 0)
        {
            settings.ImageSearch.Enabled = false;
            _refreshing = true;
            try { ImageSearchEnabled = false; }
            finally { _refreshing = false; }
            IndexError = "已移除最后一个参与检索的数据源，图片检索已关闭。";
        }
        RefreshSourceRows();
        _services.TrySaveSettings(out _);
        _ = ReloadSourcesAsync();
    }

    private void StopRegisteringDownloadSource(LibrarySource source)
    {
        // 否则启动时 EnsureDownloadSourceAsync 会重新注册并启用用户刚停用的来源。
        if (!PathIdentity.Comparer.Equals(source.RootPath, AppSettings.NormalizeRoot(_services.Downloads.RootPath))) return;
        _services.Settings.Download.AddAsSource = false;
        _refreshing = true;
        try { DownloadAddAsSource = false; }
        finally { _refreshing = false; }
    }

    private async Task RegisterDownloadSourceAsync()
    {
        try
        {
            string root = AppSettings.NormalizeRoot(_services.Downloads.RootPath);
            if (_services.Settings.Sources.Any(s => s.Enabled && PathIdentity.Comparer.Equals(s.RootPath, root))) return;
            var registered = await _services.EnsureDownloadSourceAsync(_accountLifetime.Token);
            if (IsSaving || _accountLifetime.IsCancellationRequested) return;
            if (registered is null)
            {
                if (!_services.Settings.Download.AddAsSource && DownloadAddAsSource)
                {
                    DownloadAddAsSource = false;
                    DownloadStatus = "未注册下载目录，请检查图片索引位置。";
                }
                return;
            }
            DownloadStatus = "下载目录已注册为本地库数据源";
            RefreshSourceRows();
            await ReloadSourcesAsync();
        }
        catch (OperationCanceledException) when (_accountLifetime.IsCancellationRequested) { }
        catch (Exception ex) { _services.Log.Warn("注册下载目录失败", ex); }
    }

    private async Task ReloadSourcesAsync()
    {
        if (SourcesChanged is not { } reload) return;
        try { await reload(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _services.Log.Warn("刷新本地库失败", ex);
            if (!_accountLifetime.IsCancellationRequested) RescanStatus = "刷新失败，请稍后重新扫描。";
        }
    }
}
