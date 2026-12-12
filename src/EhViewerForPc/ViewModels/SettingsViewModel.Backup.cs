using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed partial class SettingsViewModel
{
    private MobileBackup? _backupPreview;
    private string _previewRoot = "";
    internal event Action? BackupMerged;
    [ObservableProperty] private bool _backupBusy;
    [ObservableProperty] private bool _previewReady;
    [ObservableProperty] private string _backupMessage = "";

    internal async Task TransferDatabaseAsync(string path, bool export)
    {
        if (BackupBusy || IsSaving || _accountLifetime.IsCancellationRequested) return;
        DiscardBackup();
        var token = _accountLifetime.Token;
        BackupBusy = true;
        BackupMessage = export ? "正在导出…" : "正在读取…";
        try
        {
            if (export)
            {
                var data = await _services.CaptureBackupAsync(token);
                await Task.Run(() => data.Write(path, token), token);
                if (!token.IsCancellationRequested) BackupMessage = $"已导出，跳过 {data.Skipped} 条无在线标识的记录";
            }
            else
            {
                var data = await Task.Run(() => MobileBackup.Read(path, token), token);
                if (!token.IsCancellationRequested) PreviewBackup(data);
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _services.Log.Warn("Database transfer " + ex.GetType().Name);
            BackupMessage = export ? "导出失败，请选择新的可写文件" : "无法读取备份，请检查格式、大小和表结构";
        }
        finally { if (!token.IsCancellationRequested) BackupBusy = false; }
    }

    private void PreviewBackup(MobileBackup data)
    {
        _backupPreview = data;
        _previewRoot = _services.Downloads.RootPath;
        PreviewReady = true;
        BackupMessage = $"搜索书签 {data.Searches.Count}，历史 {data.History.Count}，阅读位置 {data.Bookmarks.Count}，" +
            $"本地收藏 {data.Favorites.Count}，下载 {data.Downloads.Count}，分组 {data.Labels.Count}，规则 {data.Filters.Count}，" +
            $"屏蔽用户 {data.BlockedUsers.Count}，画廊标签 {data.Tags.Count}，已跳过 {data.Skipped}。现有记录优先，新增任务暂停，目录映射仅使用安全且未占用的名称。";
    }

    [RelayCommand]
    private void DiscardBackup()
    {
        if (BackupBusy) return;
        _backupPreview = null;
        PreviewReady = false;
        BackupMessage = "";
    }

    [RelayCommand]
    private async Task MergeBackupAsync()
    {
        if (BackupBusy || IsSaving || _backupPreview is not { } data || _accountLifetime.IsCancellationRequested) return;
        var token = _accountLifetime.Token;
        BackupBusy = true;
        bool started = false;
        try
        {
            // 先检查上限，等待队列写入后再对最新设置去重，保留期间的编辑。
            EhBookmarkTransfer.Merge([.. _services.Settings.SavedSearches], data.Searches);
            var added = await Task.Run(() => _services.Downloads.RestorePaused(data, _previewRoot, token), token);
            started = true;
            token.ThrowIfCancellationRequested();
            var settings = _services.Settings;
            var searches = EhBookmarkTransfer.Merge(settings.SavedSearches, data.Searches);
            var rules = settings.Online.Filters.Select(rule => (rule.Target, rule.Text, rule.Include)).ToHashSet();
            var edits = Filters.Select(row => (row.Rule.Target, row.Rule.Text, row.Rule.Include)).ToHashSet();
            int imported = 0;
            foreach (var rule in data.Filters)
            {
                var key = (rule.Target, rule.Text, rule.Include);
                if (!rules.Add(key) || !edits.Add(key)) continue;
                settings.Online.Filters.Add(rule);
                Filters.Add(new FilterRuleViewModel(rule.Clone()));
                imported++;
            }
            OnPropertyChanged(nameof(HasFilters));
            var before = settings.Online.BlockedCommentUsers.Count;
            settings.Online.BlockedCommentUsers.UnionWith(data.BlockedUsers);
            var users = settings.Online.BlockedCommentUsers.Count - before;
            _services.TrySaveSettings(out _);
            var works = _services.MergeBackupProgress(data);
            _backupPreview = null;
            PreviewReady = false;
            BackupMerged?.Invoke();
            BackupMessage = $"已合并作品 {works}，新增搜索书签 {searches.Added}、下载 {added.Tasks}、分组 {added.Labels}、规则 {imported}、屏蔽用户 {users}。重复记录已保留原值。";
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _services.Log.Warn("Database merge " + ex.GetType().Name);
            BackupMessage = started ? "部分记录已写入，可重新合并补齐" : "无法合并，请检查下载目录、书签数量和可用空间";
        }
        finally { if (!token.IsCancellationRequested) BackupBusy = false; }
    }
}
