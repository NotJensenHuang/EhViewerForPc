using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed partial class SettingsViewModel
{
    private bool _refreshing;
    private bool _downloadRootEdited;
    private bool _imageDirectoryEdited;
    private DispatcherTimer? _editTimer;
    private readonly HashSet<string> _pending = [];
    private readonly HashSet<FilterRuleViewModel> _pendingFilters = [];
    private readonly HashSet<FavoriteSlotRowViewModel> _pendingNames = [];
    public event Action? FavoriteNamesChanged;

    // 只接收用户实际改动的字段。初始化和运行时状态回推均不提交整个编辑器。
    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshing || _accountLifetime.IsCancellationRequested) return;
        var settings = _services.Settings;
        switch (e.PropertyName)
        {
            case nameof(SelectedCategoryIndex):
                FlushPendingEdits();
                return;
            case nameof(DownloadRoot):
                _downloadRootEdited = IsDownloadRootChanged;
                return;
            case nameof(ImageSearchDirectory):
                _imageDirectoryEdited = ImageSearchDirectory.Trim() != settings.ImageSearch.StorageDirectory ||
                    ImageSearchEnabled != settings.ImageSearch.Enabled;
                IndexError = "";
                return;
            case nameof(ImageSearchEnabled):
                if (ImageSearchEnabled && !ValidateIndexDirectory(ImageSearchDirectory.Trim()))
                {
                    _imageDirectoryEdited = true;
                    return;
                }
                settings.ImageSearch.Enabled = ImageSearchEnabled;
                if (ImageSearchEnabled) CommitIndexDirectory();
                break;
            case nameof(ImageSearchProbeIndex): settings.ImageSearch.NProbe = ProbeValues[ImageSearchProbeIndex]; break;
            case nameof(ImageSearchAutoUpdate): settings.ImageSearch.AutoUpdateAfterDownload = ImageSearchAutoUpdate; break;
            case nameof(ThemeIndex): settings.Theme = (AppTheme)ThemeIndex; break;
            case nameof(CloseToTray): settings.CloseToTray = CloseToTray; break;
            case nameof(ModeIndex): settings.DefaultReadingMode = (ReadingMode)ModeIndex; break;
            case nameof(FitIndex): settings.DefaultFitMode = (FitMode)FitIndex; break;
            case nameof(BackgroundIndex): settings.ReaderBackground = (ReaderBackground)BackgroundIndex; break;
            case nameof(RightToLeft): settings.RightToLeft = RightToLeft; break;
            case nameof(ImageQualityIndex): settings.ImageQuality = ImageQualityIndex == 0 ? ImageQuality.Original : ImageQuality.Resampled; break;
            case nameof(ResampledWidthIndex): settings.ResampledWidth = SelectedResampledWidth; break;
            case nameof(ShowTagTranslations): settings.Online.ShowTagTranslations = ShowTagTranslations; break;
            case nameof(WriteThumb): settings.Download.WriteThumb = WriteThumb; break;
            case nameof(WriteHeader): settings.Download.WriteEhviewerHeader = WriteHeader; break;
            case nameof(AutoStart): settings.Download.AutoStart = AutoStart; break;
            case nameof(RefreshAfterDownload): settings.Download.RefreshLibraryOnComplete = RefreshAfterDownload; break;
            case nameof(ProxyModeIndex) or nameof(ProxyForImages) or nameof(UseDoh)
                or nameof(DirectEh) or nameof(DirectEx) or nameof(DirectNoSni):
                _pending.Add(e.PropertyName);
                FlushPendingEdits();
                return;
            case nameof(ProxyHost) or nameof(ProxyPort) or nameof(ProxyUserName) or nameof(ProxyPassword)
                or nameof(DohEndpoint) or nameof(HostsOverride) or nameof(DefaultDownloadLabel) or nameof(TagTranslationUrl)
                or nameof(MaxMegapixels) or nameof(PageCacheMegabytes) or nameof(CoverDecodeWidth)
                or nameof(OnlineCacheMegabytes) or nameof(OnlineCacheDays) or nameof(MaxConcurrentTasks) or nameof(MaxConcurrentPages):
                _pending.Add(e.PropertyName);
                ScheduleEdits();
                return;
            default: return;
        }
        _services.TrySaveSettings(out _);
    }

    internal void RefreshDefaultDownloadLabel(string label)
    {
        if (_pending.Contains(nameof(DefaultDownloadLabel))) return;
        _refreshing = true;
        try { DefaultDownloadLabel = label; }
        finally { _refreshing = false; }
    }

    private void ScheduleEdits()
    {
        if (_editTimer is null)
        {
            _editTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _editTimer.Tick += OnEditTimer;
        }
        _editTimer.Stop();
        _editTimer.Start();
    }

    private void OnEditTimer(object? sender, EventArgs args) => FlushPendingEdits(commitPath: false);

    internal void FlushPendingEdits(bool commitPath = true)
    {
        if (_accountLifetime.IsCancellationRequested) return;
        _editTimer?.Stop();
        bool changed = false;
        var settings = _services.Settings;
        if (commitPath && _imageDirectoryEdited && ValidateIndexDirectory(ImageSearchDirectory.Trim()))
        {
            CommitIndexDirectory();
            settings.ImageSearch.Enabled = ImageSearchEnabled;
            changed = true;
        }
        if (_pending.Count > 0)
        {
            bool networkChanged = ApplyNetworkEdits(settings.Network);
            changed |= networkChanged;
            foreach (string field in _pending)
            {
                switch (field)
                {
                    case nameof(MaxMegapixels): settings.MaxDecodeMegapixels = (int)MaxMegapixels; break;
                    case nameof(PageCacheMegabytes): settings.PageCacheMegabytes = (int)PageCacheMegabytes; break;
                    case nameof(CoverDecodeWidth): settings.CoverDecodeWidth = (int)CoverDecodeWidth; break;
                    case nameof(OnlineCacheMegabytes): settings.OnlineCacheMegabytes = (int)OnlineCacheMegabytes; break;
                    case nameof(OnlineCacheDays): settings.OnlineCacheDays = (int)OnlineCacheDays; break;
                    case nameof(MaxConcurrentTasks):
                        _services.Downloads.SetTaskConcurrency((int)MaxConcurrentTasks);
                        break;
                    case nameof(MaxConcurrentPages): settings.Download.MaxConcurrentPages = (int)MaxConcurrentPages; break;
                    case nameof(DefaultDownloadLabel): settings.Download.DefaultLabel = DefaultDownloadLabel.Trim(); break;
                    case nameof(TagTranslationUrl):
                        if (!IsValidTagAddress()) continue;
                        settings.Online.TagTranslationUrl = string.IsNullOrWhiteSpace(TagTranslationUrl)
                            ? OnlineSettings.DefaultTagTranslationUrl : TagTranslationUrl.Trim();
                        TagTranslationStatus = "标签翻译库地址已生效";
                        break;
                    default: continue;
                }
                changed = true;
            }
            _pending.Clear();
            if (networkChanged)
            {
                _services.ReloadNetwork();
                NetworkStatus = "网络设置已生效";
            }
        }
        if (_pendingFilters.Count > 0)
        {
            foreach (var row in _pendingFilters)
            {
                var rules = settings.Online.Filters;
                var saved = row.SavedRule;
                saved.Text = row.Text.Trim();
                saved.Target = row.Rule.Target;
                saved.Enabled = row.Enabled;
                saved.Include = row.Include;
                if (saved.Text.Length == 0) rules.Remove(saved);
                else if (!rules.Contains(saved)) rules.Add(saved);
            }
            _pendingFilters.Clear();
            FilterStatus = $"{settings.Online.Filters.Count} 条规则";
            changed = true;
        }
        if (_pendingNames.Count > 0)
        {
            var names = settings.Account.FavoriteSlotNames;
            foreach (var row in _pendingNames)
            {
                string name = row.Name.Trim();
                names[row.Slot] = name.Length == 0 ? row.SlotLabel : name[..Math.Min(32, name.Length)];
            }
            _pendingNames.Clear();
            FavoriteNamesChanged?.Invoke();
            changed = true;
        }
        if (changed) _services.TrySaveSettings(out _);
    }

    private bool IsValidTagAddress()
    {
        if (string.IsNullOrWhiteSpace(TagTranslationUrl) || (Uri.TryCreate(TagTranslationUrl.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" && uri.Host.Length > 0)) return true;
        TagTranslationStatus = "请输入完整的 HTTP 或 HTTPS 地址，或留空使用默认地址。";
        return false;
    }

    private void AddFilterRow(FilterRule rule)
    {
        var row = new FilterRuleViewModel(rule);
        row.PropertyChanged += OnFilterChanged;
        Filters.Add(row);
    }

    private void OnFilterChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not FilterRuleViewModel row || args.PropertyName == nameof(row.ModeText)) return;
        _pendingFilters.Add(row);
        if (args.PropertyName == nameof(row.Text)) ScheduleEdits();
        else FlushPendingEdits();
    }

    private void OnFavoriteNameChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not FavoriteSlotRowViewModel row || _refreshing) return;
        _pendingNames.Add(row);
        ScheduleEdits();
    }

    private string _proxyError = "";
    private string _dohError = "";
    private string _hostsError = "";
    public string NetworkError => string.Join(" ", new[] { _proxyError, _dohError, _hostsError }.Where(s => s.Length > 0));

    private bool ApplyNetworkEdits(NetworkSettings network)
    {
        var previous = NetworkValues(network);
        string previousError = NetworkError;
        if (_pending.Contains(nameof(ProxyModeIndex)) || _pending.Contains(nameof(ProxyHost)) ||
            _pending.Contains(nameof(ProxyPort)) || _pending.Contains(nameof(ProxyUserName)) || _pending.Contains(nameof(ProxyPassword)))
        {
            _proxyError = "";
            if (!IsManualProxy)
            {
                network.ProxyMode = (ProxyMode)ProxyModeIndex;
            }
            else if (Uri.CheckHostName(ProxyHost.Trim()) == UriHostNameType.Unknown ||
                     !Uri.TryCreate($"http://{ProxyHost.Trim()}:80", UriKind.Absolute, out _) ||
                     !int.TryParse(ProxyPort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
            {
                _proxyError = "手动代理尚未生效，请填写主机名和 1 至 65535 的端口。";
            }
            else
            {
                network.ProxyMode = (ProxyMode)ProxyModeIndex;
                network.ProxyHost = ProxyHost.Trim();
                network.ProxyPort = port;
                network.ProxyUserName = ProxyUserName.Trim();
                network.ProxyPassword = ProxyPassword;
            }
        }
        if (_pending.Contains(nameof(UseDoh)) || _pending.Contains(nameof(DohEndpoint)))
        {
            _dohError = "";
            if (UseDoh && (!Uri.TryCreate(DohEndpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host.Length == 0))
                _dohError = "DoH 尚未生效，请填写完整的 HTTPS 地址。";
            else
            {
                network.DnsOverHttps = UseDoh;
                if (UseDoh) network.DohEndpoint = DohEndpoint.Trim();
            }
        }
        if (_pending.Contains(nameof(HostsOverride)))
        {
            _hostsError = "";
            foreach (string raw in HostsOverride.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || EhHttp.ParseHosts(line).Count > 0) continue;
                _hostsError = "自定义 hosts 尚未生效，请每行填写域名和 IP。";
                break;
            }
            if (_hostsError.Length == 0)
            {
                network.HostsOverride = HostsOverride;
            }
        }
        if (_pending.Contains(nameof(ProxyForImages))) { network.ProxyForImages = ProxyForImages; }
        if (_pending.Contains(nameof(DirectEh))) { network.DirectEHAddresses = DirectEh; }
        if (_pending.Contains(nameof(DirectEx))) { network.DirectExAddresses = DirectEx; }
        if (_pending.Contains(nameof(DirectNoSni))) { network.DirectTryWithoutSni = DirectNoSni; }
        if (previousError != NetworkError) OnPropertyChanged(nameof(NetworkError));
        return previous != NetworkValues(network);
    }

    // 只有有效配置发生变化才重建连接池。还原输入、前后空格变化、修复为上次有效值都不打断在途请求。
    private static (ProxyMode, string, int, string, string, bool, bool, string, string, bool, bool, bool) NetworkValues(NetworkSettings network) =>
        (network.ProxyMode, network.ProxyHost, network.ProxyPort, network.ProxyUserName, network.ProxyPassword,
            network.ProxyForImages, network.DnsOverHttps, network.DohEndpoint, network.HostsOverride,
            network.DirectEHAddresses, network.DirectExAddresses, network.DirectTryWithoutSni);
}
