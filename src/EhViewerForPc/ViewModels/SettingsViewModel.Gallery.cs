using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Models;

namespace EhViewerForPc.ViewModels;

public sealed partial class SettingsViewModel
{
    internal bool AddHiddenTag(string term, FilterTarget target = FilterTarget.Tag)
    {
        if (string.IsNullOrWhiteSpace(term)) return false;
        var rules = _services.Settings.Online.Filters;
        if (rules.Any(rule => rule.Target == target && !rule.Include && rule.Enabled &&
            string.Equals(rule.Text, term, StringComparison.OrdinalIgnoreCase))) return false;

        var rule = new FilterRule { Text = term, Target = target };
        rules.Add(rule);
        Filters.Add(new FilterRuleViewModel(rule.Clone()));
        OnPropertyChanged(nameof(HasFilters));
        FilterStatus = $"已加入本机过滤 · {term}";
        _services.TrySaveSettings(out _);
        return true;
    }

    [ObservableProperty] private string _blockedUserInput = "";
    [ObservableProperty] private string _blockStatus = "";
    [ObservableProperty] private string? _selectedBlockedUser;

    // 评论页也可直接修改名单。设置页只编辑当前输入，不持有另一份待保存的名单。
    public string[] BlockedUsers => _services.Settings.Online.BlockedCommentUsers.Order(StringComparer.Ordinal).ToArray();
    public bool HasBlockedUsers => _services.Settings.Online.BlockedCommentUsers.Count > 0;

    public bool ShowGalleryComments
    {
        get => _services.Settings.Online.ShowGalleryComments;
        set
        {
            if (value == ShowGalleryComments) return;
            _services.Settings.Online.ShowGalleryComments = value;
            _services.SaveGalleryPreferences();
        }
    }

    public bool ShowGalleryRating
    {
        get => _services.Settings.Online.ShowGalleryRating;
        set
        {
            if (value == ShowGalleryRating) return;
            _services.Settings.Online.ShowGalleryRating = value;
            _services.SaveGalleryPreferences();
        }
    }

    public IReadOnlyList<string> DefaultFavoriteOptions { get; } =
        ["每次选择", .. Enumerable.Range(0, 10).Select(i => $"云端分类 {i}"), "本地收藏"];

    public int DefaultFavoriteIndex
    {
        get => _services.Settings.Online.DefaultFavoriteSlot is -2 ? 11 : _services.Settings.Online.DefaultFavoriteSlot + 1;
        set
        {
            if (value is < 0 or > 11 || value == DefaultFavoriteIndex) return;
            _services.Settings.Online.DefaultFavoriteSlot = value == 11 ? -2 : value - 1;
            _services.TrySaveSettings(out _);
            OnPropertyChanged();
        }
    }

    private void OnGalleryPreferencesChanged(object? sender, EventArgs args)
    {
        OnPropertyChanged(nameof(ShowGalleryComments));
        OnPropertyChanged(nameof(ShowGalleryRating));
        OnPropertyChanged(nameof(BlockedUsers));
        OnPropertyChanged(nameof(HasBlockedUsers));
    }

    [RelayCommand]
    private void AddBlockedUser()
    {
        string name = BlockedUserInput.Trim();
        if (name.Length == 0) { BlockStatus = "请输入完整用户名"; return; }
        if (!_services.SetCommentUserBlocked(name, true)) { BlockStatus = "该用户已在屏蔽名单中"; return; }
        BlockedUserInput = "";
        SelectedBlockedUser = name;
        BlockStatus = $"已屏蔽 {name}";
    }

    [RelayCommand]
    private void UnblockUser()
    {
        if (SelectedBlockedUser is not { } name) { BlockStatus = "请先选择用户"; return; }
        if (_services.SetCommentUserBlocked(name, false)) BlockStatus = $"已解除对 {name} 的屏蔽";
    }
}
