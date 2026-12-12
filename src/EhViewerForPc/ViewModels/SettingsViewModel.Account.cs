using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Imaging;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed partial class SettingsViewModel
{
    private readonly CancellationTokenSource _accountLifetime = new();
    private string _accountMember = "";
    private long? _resetCost;
    private int _accountGeneration;
    [ObservableProperty] private bool _directEh;
    [ObservableProperty] private bool _directEx;
    [ObservableProperty] private bool _directNoSni;
    [ObservableProperty] private string _profileName = "";
    [ObservableProperty] private IImageRequest? _profileAvatar;
    [ObservableProperty] private string _accountInfo = "";
    [ObservableProperty] private string _accountMessage = "";
    [ObservableProperty] private string _personalSettings = "";
    [ObservableProperty] private bool _showCookieNotice;
    [ObservableProperty] private bool _confirmResetQuota;
    [ObservableProperty] private bool _canResetQuota;
    [ObservableProperty] private bool _loadingAccountInfo;
    [ObservableProperty] private string _privacyMessage = "";
    [ObservableProperty] private bool _checkingPin;
    public bool PinEnabled => !string.IsNullOrEmpty(_services.Settings.StartupPinHash);
    public string[] ResolutionChoices { get; } = ["站点默认", "250 像素", "300 像素"];

    public int ResolutionChoice
    {
        get => _services.Settings.Online.ThumbnailResolution switch { 250 => 1, 300 => 2, _ => 0 };
        set
        {
            if (value is < 0 or > 2 || value == ResolutionChoice) return;
            _services.Settings.Online.ThumbnailResolution = value switch { 1 => 250, 2 => 300, _ => 0 };
            _services.TrySaveSettings(out _);
            OnPropertyChanged();
        }
    }

    public bool FixThumbnail
    {
        get => _services.Settings.Online.FixThumbnailUrl;
        set
        {
            if (FixThumbnail == value) return;
            _services.Settings.Online.FixThumbnailUrl = value;
            _services.TrySaveSettings(out _);
            OnPropertyChanged();
        }
    }

    public bool ShowSiteEvents
    {
        get => _services.Settings.Online.ShowSiteEvents;
        set
        {
            if (ShowSiteEvents == value) return;
            _services.Settings.Online.ShowSiteEvents = value;
            _services.TrySaveSettings(out _);
            OnPropertyChanged();
        }
    }

    private void ClearAccountPreview()
    {
        _accountGeneration++;
        _accountMember = "";
        _resetCost = null;
        ShowCookieNotice = CanResetQuota = ConfirmResetQuota = false;
        AccountMessage = AccountInfo = ProfileName = PersonalSettings = "";
        ProfileAvatar = null;
    }

    [RelayCommand]
    private void ToggleCookieNotice()
    {
        if (!IsSignedIn) return;
        _accountMember = _services.Online.Session.UserName;
        ShowCookieNotice = !ShowCookieNotice;
    }

    internal string ConsumeConfirmedCookie()
    {
        if (!ShowCookieNotice || !IsSignedIn || _accountMember != _services.Online.Session.UserName) return "";
        ShowCookieNotice = false;
        return string.Join("; ", _services.Online.Session.Snapshot().Select(p => p.Key + "=" + p.Value));
    }

    [RelayCommand]
    private void PrepareReset() => ConfirmResetQuota = CanResetQuota && !LoadingAccountInfo;

    [RelayCommand]
    private void CancelReset() => ConfirmResetQuota = false;

    [RelayCommand]
    private async Task AccountActionAsync(string? action)
    {
        if (_accountLifetime.IsCancellationRequested || !IsSignedIn || LoadingAccountInfo || AccountBusy) return;
        var client = _services.Online;
        var member = client.Session.UserName;
        var generation = _accountGeneration;
        var token = _accountLifetime.Token;
        bool Current() => !token.IsCancellationRequested && generation == _accountGeneration && member == client.Session.UserName;
        bool reset = action == "Reset";
        if (reset && (!ConfirmResetQuota || !CanResetQuota || !_resetCost.HasValue || member != _accountMember)) return;
        LoadingAccountInfo = true;
        ShowCookieNotice = ConfirmResetQuota = false;
        AccountMessage = "正在请求…";
        try
        {
            switch (action)
            {
                case "Profile":
                    var profile = await client.GetProfileAsync(token);
                    if (!Current()) return;
                    ProfileName = profile.Name;
                    ProfileAvatar = profile.Avatar.Length > 0 ? _services.OnlineImages.CreateThumbnailRequest(profile.Avatar) : null;
                    AccountMessage = "已读取论坛资料";
                    break;
                case "Preferences":
                    var options = await client.GetSitePreferencesAsync(token);
                    if (!Current()) return;
                    PersonalSettings = string.Join(Environment.NewLine, options);
                    AccountMessage = options.Length > 0 ? "当前账号的站点选项，更改请打开站点设置" : "未识别站点选项";
                    break;
                case "Quota":
                case "Reset":
                    CanResetQuota = false;
                    var result = reset ? await client.ResetQuotaAsync(member, _resetCost!.Value, token)
                                       : await client.GetAccountOverviewAsync(token);
                    if (!Current()) return;
                    _accountMember = member;
                    _resetCost = result.ResetGp;
                    string quota = result.Limits switch
                    {
                        null => "未识别图片额度",
                        { IsUnrestricted: true } => "当前不限量",
                        var limits => $"已用 {limits.Used:N0} / {limits.Maximum:N0}",
                    };
                    string cost = result.ResetGp is long gp ? $"重置费用 {gp:N0} GP" : "未提供重置费用";
                    AccountInfo = string.Join(" · ", new[] { quota, cost, result.Funds }.Where(s => s.Length != 0));
                    if (ShowSiteEvents && result.Event.Length > 0) AccountInfo += Environment.NewLine + result.Event;
                    CanResetQuota = !reset && result.CanReset;
                    AccountMessage = reset ? "已提交，请核对返回的额度与费用。再次操作前请刷新。" : "";
                    break;
            }
        }
        catch (Exception error)
        {
            if (Current()) AccountMessage = reset ? "未能确认结果，请先刷新核对额度，避免重复扣费。" : error.Message;
        }
        finally { if (!token.IsCancellationRequested) LoadingAccountInfo = false; }
    }

    public bool PreventCapture
    {
        get => _services.Settings.ExcludeWindowFromCapture;
        set
        {
            if (PreventCapture == value) return;
            _services.Settings.ExcludeWindowFromCapture = value;
            _services.TrySaveSettings(out _);
            OnPropertyChanged();
        }
    }

    public string SidebarBackground
    {
        get => _services.Settings.SidebarBackground;
        set
        {
            if (value == SidebarBackground) return;
            _services.Settings.SidebarBackground = value;
            _services.TrySaveSettings(out _);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SidebarImage));
        }
    }

    public IImageRequest? SidebarImage => string.IsNullOrEmpty(SidebarBackground) ? null :
        new SidebarImageRequest(SidebarBackground, _services.Images);

    private sealed class SidebarImageRequest(string path, ImageLoader loader) : IImageRequest
    {
        public string Key => "sidebar:" + path;
        public Task<DecodedImage?> LoadAsync(int width, int height, CancellationToken token,
            IProgress<ImageLoadStatus>? progress = null) => loader.LoadFileAsync(path, width, height, token);
    }

    internal static string HashPin(string pin)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] derived = Rfc2898DeriveBytes.Pbkdf2(pin, salt, 600000, HashAlgorithmName.SHA256, 32);
        return Convert.ToBase64String([.. salt, .. derived]);
    }

    internal static bool MatchesPin(string pin, string encoded)
    {
        Span<byte> bytes = stackalloc byte[48];
        if (!Convert.TryFromBase64String(encoded, bytes, out int count) || count != bytes.Length) return false;
        return CryptographicOperations.FixedTimeEquals(bytes[16..], Rfc2898DeriveBytes.Pbkdf2(pin, bytes[..16], 600000, HashAlgorithmName.SHA256, 32));
    }

    internal async Task ChangePinAsync(string current, string next, string confirmation, bool disable)
    {
        if (CheckingPin || _accountLifetime.IsCancellationRequested) return;
        if (!disable && (next.Length is < 6 or > 32 || !next.All(char.IsAsciiDigit) || next != confirmation))
        {
            PrivacyMessage = "请输入两次相同的 6 至 32 位数字";
            return;
        }
        string saved = _services.Settings.StartupPinHash;
        CheckingPin = true;
        try
        {
            if (saved.Length > 0 && !await Task.Run(() => MatchesPin(current, saved)))
            {
                PrivacyMessage = "原启动码不正确";
                return;
            }
            var replacement = disable ? "" : await Task.Run(() => HashPin(next));
            if (_accountLifetime.IsCancellationRequested) return;
            _services.Settings.StartupPinHash = replacement;
            if (!_services.TrySaveSettings(out var error))
            {
                _services.Settings.StartupPinHash = saved;
                PrivacyMessage = error ?? "未能保存启动码";
                return;
            }
            OnPropertyChanged(nameof(PinEnabled));
            PrivacyMessage = disable ? "已停用启动保护" : "已设置，下次启动时需要输入";
        }
        catch (Exception error) { PrivacyMessage = error.Message; }
        finally { CheckingPin = false; }
    }
}
