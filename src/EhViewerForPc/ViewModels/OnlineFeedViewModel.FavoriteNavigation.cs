using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed partial class OnlineFeedViewModel
{
    private IReadOnlyList<EhFavoriteGroup> _favoriteGroups = [];
    private string _favoriteOrder = "";

    [ObservableProperty] private string _favoriteJump = "";

    public string FavoriteOrderAction => _favoriteOrder == "f" ? "改按发布时间" : "改按收藏时间";

    public void RefreshFavoriteNames()
    {
        if (!IsFavorites) return;
        if (_favoriteAccount != _services.Online.Session.UserName || _favoriteSite != _host.Site)
        {
            _favoriteGroups = [];
            _favoriteOrder = "";
            OnPropertyChanged(nameof(FavoriteOrderAction));
        }
        for (int slot = 0; slot < 10; slot++)
        {
            string localName = _services.Settings.Account.FavoriteSlotName(slot);
            if (_favoriteGroups.Count == 10)
            {
                var group = _favoriteGroups[slot];
                string label = localName == "分类 " + slot ? group.Name : localName;
                Tabs[slot].Label = $"{label} · {group.Count}";
            }
            else Tabs[slot].Label = localName;
        }
        Tabs[10].Label = _favoriteGroups.Count == 10 ? $"全部 · {_favoriteGroups.Sum(g => (long)g.Count)}" : "全部";
    }

    private void UpdateFavoriteGroups(EhGalleryListPage page)
    {
        if (!IsCloudFavorites) return;
        _favoriteGroups = page.FavoriteGroups;
        _favoriteOrder = page.FavoriteOrder;
        RefreshFavoriteNames();
        OnPropertyChanged(nameof(FavoriteOrderAction));
    }

    [RelayCommand]
    private void RandomFavorite()
    {
        if (_disposed || Selecting || IsBusy) return;
        if (Items.Count == 0) { StatusText = "当前列表没有可供随机选择的作品"; return; }
        _host.OpenGallery(Items[Random.Shared.Next(Items.Count)].Summary);
    }

    [RelayCommand]
    private async Task RandomAcrossPagesAsync()
    {
        if (_disposed || !IsCloudFavorites || Selecting || IsBusy) return;
        // 沿站点提供的下一页链接扩充候选，避免伪造游标或无界遍历。
        var revision = ListRevision;
        for (int i = 0; i < 4 && HasMore; i++)
        {
            int before = _urlIndex;
            await LoadAsync(false);
            if (_disposed || revision != ListRevision || Selecting || IsBusy || _urlIndex == before) return;
        }
        RandomFavorite();
    }

    [RelayCommand]
    private Task ChangeFavoriteOrderAsync() =>
        LoadFavoritePositionAsync(order: _favoriteOrder == "f" ? "p" : "f");

    [RelayCommand]
    private Task JumpFavoriteAsync()
    {
        string value = FavoriteJump.Trim();
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return LoadFavoritePositionAsync(seek: date);
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int page) && page > 0)
            return LoadFavoritePositionAsync(page: page - 1);
        StatusText = "请输入从 1 开始的页码或日期，例如 2026-01-31";
        return Task.CompletedTask;
    }

    private Task LoadFavoritePositionAsync(int page = 0, string? order = null, DateOnly? seek = null)
    {
        if (_disposed || !IsCloudFavorites || IsBusy || Selecting) return Task.CompletedTask;
        string url = EhUrls.Favorites(_host.Site, _favoriteSlot, new() { Query = FavoriteQuery.Trim() }, page, order, seek);
        ResetList();
        return FetchListAsync(url, page, reset: true);
    }
}
