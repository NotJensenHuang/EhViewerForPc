using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed class UserTagRow(EhUserTag tag, UserTagsViewModel owner)
{
    public EhUserTag Tag => tag;
    public string Term => tag.Term;
    public string State => tag.Hidden ? "已隐藏" : tag.Watched ? "已关注" : "已标记";
    public bool CanRemove => tag.CanRemove;
    public IRelayCommand SearchCommand { get; } = new RelayCommand(() => owner.Search(tag));
    public IRelayCommand RemoveCommand { get; } = new RelayCommand(() => owner.RequestRemoval(tag));
}

public sealed partial class UserTagsViewModel : ObservableObject, IDisposable
{
    private readonly EhClient _client;
    private readonly IOnlineHost _host;
    private readonly EhSite _site;
    private readonly CancellationTokenSource _lifetime = new();
    private string? _account;
    private bool _disposed;
    private PendingChange? _change;

    private sealed record PendingChange(string Term, bool Hide, EhUserTag? Remove);

    public UserTagsViewModel(EhClient client, IOnlineHost host, EhSite site, string term = "")
    {
        _client = client;
        _host = host;
        _site = site;
        _input = term;
    }

    [ObservableProperty] private string _input;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private IReadOnlyList<UserTagRow> _rows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit))]
    private bool _busy;

    public string SiteName => _site == EhSite.ExHentai ? "ExHentai" : "E-Hentai";
    public bool CanEdit => !Busy && !Confirming && _account != null;
    public bool Confirming => _change != null;
    public string Confirmation => _change is { } action
        ? $"确认在 {SiteName} 当前账号{(action.Remove != null ? "删除" : action.Hide ? "隐藏" : "关注")}标签“{action.Term}”？" : "";

    [RelayCommand]
    private void OpenWebsite() => _host.OpenExternal(EhUrls.MyTags(_site));

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_disposed || Busy) return;
        SetPending(null);
        InvalidateList();
        if (!_client.IsSignedIn) { Status = "请先登录后刷新我的标签"; return; }
        string account = _client.Session.UserName;
        Busy = true;
        Status = "正在读取标签…";
        try
        {
            var tags = await _client.GetUserTagsAsync(_site, _lifetime.Token);
            if (_disposed || !CheckAccount(account)) return;
            _account = account;
            SetRows(tags);
            Status = tags.Count == 0 ? "当前标签集为空" : $"当前标签集 · {tags.Count} 条";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or EhException or OperationCanceledException)
        {
            if (!_disposed) Status = $"读取失败，{e.Message}";
        }
        finally { if (!_disposed) Busy = false; }
    }

    private void InvalidateList()
    {
        _account = null;
        Rows = [];
        OnPropertyChanged(nameof(CanEdit));
    }

    private bool CheckAccount(string? expected)
    {
        if (expected != null && expected == _client.Session.UserName && _client.IsSignedIn) return true;
        InvalidateList();
        SetPending(null);
        Status = "登录状态已变化，请刷新后核实当前账号的标签";
        return false;
    }

    internal void SetRows(IReadOnlyList<EhUserTag> tags) =>
        Rows = tags.Select(t => new UserTagRow(t, this)).ToArray();

    internal void Search(EhUserTag tag)
    {
        if (_disposed || !CanEdit || !CheckAccount(_account)) return;
        _host.SearchOnline(_site, new() { Mode = EhSearchMode.Tag, Query = tag.Term, AdvancedEnabled = false });
    }

    internal void RequestRemoval(EhUserTag tag)
    {
        if (_disposed || !CanEdit || !tag.CanRemove || !Rows.Any(row => ReferenceEquals(row.Tag, tag))) return;
        if (CheckAccount(_account)) SetPending(new(tag.Term, false, tag));
    }

    [RelayCommand] private void Watch() => Prepare(false);
    [RelayCommand] private void Hide() => Prepare(true);

    private void Prepare(bool hide)
    {
        if (_disposed || !CanEdit || !CheckAccount(_account)) return;
        string term = Input.Trim();
        if (term.Length == 0 || term.EndsWith(':') || term.Any(char.IsControl))
        {
            Status = "请填写完整标签，例如 artist:alice";
            return;
        }
        if (Rows.Any(r => string.Equals(r.Term, term, StringComparison.OrdinalIgnoreCase)))
        {
            Status = "当前标签集已有该标签，如需更改请打开站点页面";
            return;
        }
        SetPending(new(term, hide, null));
    }

    private void SetPending(PendingChange? change)
    {
        _change = change;
        OnPropertyChanged(nameof(Confirming));
        OnPropertyChanged(nameof(Confirmation));
        OnPropertyChanged(nameof(CanEdit));
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!Busy) SetPending(null);
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (_disposed || Busy || _change is not { } change || !CheckAccount(_account)) return;
        Busy = true;
        SetPending(null);
        Status = "正在提交…";
        try
        {
            var updated = change.Remove is { } remove
                ? await _client.RemoveUserTagAsync(_site, remove, _lifetime.Token)
                : await _client.AddUserTagAsync(_site, change.Term, change.Hide, _lifetime.Token);
            if (_disposed || !CheckAccount(_account)) return;
            bool verified;
            if (change.Remove is { } deleted)
            {
                var remaining = updated.Select(t => t.Id).ToHashSet();
                verified = !remaining.Contains(deleted.Id) && !updated.Any(SameTerm) &&
                           Rows.All(r => r.Tag.Id == deleted.Id || remaining.Contains(r.Tag.Id));
            }
            else verified = updated.Any(t => SameTerm(t) && (change.Hide ? t.Hidden : t.Watched));
            if (!verified)
            {
                InvalidateList();
                Status = "站点未确认本次修改，请刷新核实后再操作";
                return;
            }
            SetRows(updated);
            if (change.Remove == null) Input = "";
            Status = $"已更新 {change.Term} · 当前 {updated.Count} 条";
            bool SameTerm(EhUserTag tag) => string.Equals(tag.Term, change.Term, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or EhException or OperationCanceledException)
        {
            if (_disposed) return;
            InvalidateList();
            Status = $"未能确认结果，请刷新核实。{e.Message}";
        }
        finally { if (!_disposed) Busy = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
