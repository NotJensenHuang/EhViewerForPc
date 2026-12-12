using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string Repository = "https://github.com/NotJensenHuang/EhViewerForPc";
    private static readonly Version CurrentVersion = typeof(SettingsViewModel).Assembly.GetName().Version!;
    public string VersionText => $"EhViewer for PC  {CurrentVersion.ToString(3)}";
    internal event Action? RefreshDownloadPathsRequested;
    [ObservableProperty] private string _maintenanceMessage = "";
    [ObservableProperty] private string _updateMessage = "";
    [ObservableProperty] private bool _checkingVersion;

    public bool CheckUpdatesAtStartup
    {
        get => _services.Settings.CheckUpdatesAtStartup;
        set
        {
            if (value == CheckUpdatesAtStartup) return;
            _services.Settings.CheckUpdatesAtStartup = value;
            SaveMaintenancePreference();
            OnPropertyChanged();
        }
    }

    public bool SaveCrashLog
    {
        get => _services.Settings.SaveCrashLog;
        set
        {
            if (value == SaveCrashLog) return;
            _services.Settings.SaveCrashLog = value;
            SaveMaintenancePreference();
            OnPropertyChanged();
        }
    }

    public bool SaveFailedPageStructure
    {
        get => _services.Settings.SaveFailedPageStructure;
        set
        {
            if (value == SaveFailedPageStructure) return;
            _services.Settings.SaveFailedPageStructure = value;
            SaveMaintenancePreference();
            OnPropertyChanged();
        }
    }

    private void SaveMaintenancePreference()
    {
        if (!_services.TrySaveSettings(out _)) MaintenanceMessage = "暂时无法保存设置";
    }

    [RelayCommand]
    private void ClearMemory()
    {
        AnimationFramePool.Clear();
        _services.Online.ClearResolvedImages();
        _services.MangaTranslation.RequestWorkerRelease();
        MaintenanceMessage = "已清理空闲动画帧和图片地址缓存，翻译进程会在空闲时释放";
    }

    [RelayCommand]
    private void RefreshDownloadPaths()
    {
        RefreshDownloadPathsRequested?.Invoke();
        MaintenanceMessage = "已清除下载目录核对缓存，正在重新检查暂停与失败任务的缺页";
    }

    internal async Task ExportLogAsync(string path)
    {
        if (_accountLifetime.IsCancellationRequested) return;
        var token = _accountLifetime.Token;
        try
        {
            await Task.Run(() => _services.Log.ExportSummary(path, token), token);
            if (!token.IsCancellationRequested) MaintenanceMessage = "已导出诊断摘要";
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) MaintenanceMessage = "导出失败，请选择可写的新文件";
        }
    }

    [RelayCommand]
    private void OpenProject(string? page)
    {
        var suffix = page switch
        {
            "help" => "#readme",
            "issues" => "/issues",
            "releases" => "/releases",
            _ => "",
        };
        try { PlatformLauncher.Open(Repository + suffix); }
        catch (Exception) { UpdateMessage = "无法打开浏览器"; }
    }

    [RelayCommand]
    private Task CheckVersionAsync() => CheckStartupVersionAsync(null);

    internal async Task CheckStartupVersionAsync(Action<string>? notify)
    {
        if (CheckingVersion || _accountLifetime.IsCancellationRequested) return;
        CheckingVersion = true;
        var token = _accountLifetime.Token;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var data = await _services.Online.DownloadExternalAsync(
                "https://api.github.com/repos/NotJensenHuang/EhViewerForPc/releases/latest", timeout.Token);
            if (token.IsCancellationRequested || (notify != null && !CheckUpdatesAtStartup)) return;
            using var json = JsonDocument.Parse(data);
            var tag = json.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
            if (!Version.TryParse(tag, out var next)) throw new InvalidDataException();
            UpdateMessage = next > CurrentVersion ? $"发现新版本 {next}，可在发布页查看" : "当前已是最新稳定版本";
            if (next > CurrentVersion) notify?.Invoke(UpdateMessage);
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) UpdateMessage = "未能读取稳定版本，请稍后重试或查看发布页";
        }
        finally
        {
            if (!token.IsCancellationRequested) CheckingVersion = false;
        }
    }
}
