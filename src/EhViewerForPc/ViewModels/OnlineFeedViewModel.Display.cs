using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.ViewModels;

public sealed partial class OnlineFeedViewModel
{
    private OnlineSettings Options => _services.Settings.Online;
    internal event Action<string>? CopyRequested;
    internal void RequestCopy(string value) => CopyRequested?.Invoke(value);
    private readonly CancellationTokenSource _displayLifetime = new();
    private int _tagRequest;
    private CancellationTokenSource? _autoUpdate;
    private readonly List<string> _tagTerms = [];
    private EhSite? _tagSite;
    [ObservableProperty] private bool _showDisplay;
    [ObservableProperty] private string _jumpPosition = "";
    [ObservableProperty] private TagLookupItem[] _cardTags = [];
    [ObservableProperty] private string _cardTagTitle = "";
    [ObservableProperty] private TagLookupItem[] _pickedTags = [];
    [ObservableProperty] private string _tagGroup = "全部";
    [ObservableProperty] private string[] _suggestions = [];
    public string[] TagGroups { get; } = ["全部", "artist", "group", "language", "parody", "character", "female", "male", "mixed", "other", "reclass", "cosplayer"];
    public string[] DisplaySizes { get; } = ["小", "中", "大"];
    public string[] StartTabs { get; } = ["首页", "热门", "订阅"];
    public LocalCopyDeletionViewModel? Deletion => (_host as ShellViewModel)?.Library.Deletion;
    public string TagStackText => string.Join(" + ", _tagTerms);
    public bool HasTagLayers => _tagTerms.Count > 0;
    public bool DetailRows
    {
        get => Options.DetailRows;
        set
        {
            if (value == DetailRows) return;
            Options.DetailRows = value;
            OnPropertyChanged(nameof(DisplaySize));
            SaveDisplay();
        }
    }

    public int DisplaySize
    {
        get => Math.Clamp(DetailRows ? Options.DetailSize : Options.CardSize, 0, 2);
        set
        {
            if (value is < 0 or > 2 || value == DisplaySize) return;
            if (DetailRows) Options.DetailSize = value;
            else Options.CardSize = value;
            SaveDisplay();
        }
    }
    public double ItemHeight => DetailRows ? 156 + 32 * DisplaySize : 308 + 44 * DisplaySize;
    public double ItemWidth => DetailRows ? 460 : 172 + 24 * DisplaySize;
    public int StartTab
    {
        get => Math.Clamp(Options.StartTab, 0, 2);
        set
        {
            if (value is < 0 or > 2 || value == StartTab) return;
            Options.StartTab = value;
            SaveDisplay();
        }
    }
    public bool PreferJapanese
    {
        get => Options.PreferJapanese;
        set
        {
            if (value == PreferJapanese) return;
            Options.PreferJapanese = value;
            SaveDisplay();
        }
    }
    public bool ShowPageCounts
    {
        get => Options.ShowPageCounts;
        set
        {
            if (value == ShowPageCounts) return;
            Options.ShowPageCounts = value;
            SaveDisplay();
        }
    }
    public bool ShowCardProgress
    {
        get => Options.ShowCardProgress;
        set
        {
            if (value == ShowCardProgress) return;
            Options.ShowCardProgress = value;
            SaveDisplay();
        }
    }
    public bool StackTags
    {
        get => Options.StackTags;
        set
        {
            if (value == StackTags) return;
            Options.StackTags = value;
            if (!value) ClearLayers();
            SaveDisplay();
        }
    }
    public bool RememberVisits
    {
        get => Options.RememberVisits;
        set
        {
            if (value == RememberVisits) return;
            Options.RememberVisits = value;
            SaveDisplay();
        }
    }
    public bool CheckClipboard
    {
        get => Options.CheckClipboard;
        set
        {
            if (value == CheckClipboard) return;
            Options.CheckClipboard = value;
            SaveDisplay();
        }
    }
    public bool AutoUpdateTags
    {
        get => Options.AutoUpdateTags;
        set
        {
            if (value == AutoUpdateTags) return;
            Options.AutoUpdateTags = value;
            if (!value) _autoUpdate?.Cancel();
            else _ = CheckTagUpdateAsync();
            SaveDisplay();
        }
    }

    private void SaveDisplay([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        _services.TrySaveSettings(out _);
        OnPropertyChanged(name);
        if (name is nameof(DetailRows) or nameof(DisplaySize) or nameof(ShowCardProgress) or nameof(PreferJapanese) or nameof(ShowPageCounts))
            RefreshDisplay();
    }

    internal void RefreshDisplay()
    {
        OnPropertyChanged(nameof(ItemHeight));
        OnPropertyChanged(nameof(ItemWidth));
        foreach (var item in Items) item.RefreshDisplay();
    }

    internal async Task CheckTagUpdateAsync()
    {
        if (_disposed || !AutoUpdateTags || _autoUpdate != null ||
            DateTimeOffset.TryParse(Options.TagTranslationUpdatedUtc, out var last) &&
            DateTimeOffset.UtcNow - last < TimeSpan.FromDays(1)) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_displayLifetime.Token);
        _autoUpdate = stop;
        try
        {
            if (await _services.TagTranslation.UpdateAsync(null, stop.Token) && !stop.IsCancellationRequested)
                _services.TrySaveSettings(out _);
        }
        catch (Exception e)
        {
            if (!stop.IsCancellationRequested) _services.Log.Warn("Tag update failed", e);
        }
        finally { _autoUpdate = null; }
    }

    [RelayCommand] private void ToggleDisplay() => ShowDisplay = !ShowDisplay;

    [RelayCommand]
    private async Task JumpListAsync()
    {
        if (_disposed || IsBusy || Selecting || IsFavorites || ShowRankingOverview || _imageResults) return;
        string input = JumpPosition.Trim();
        if (int.TryParse(input, out int page) && page > 0)
        {
            string url = BuildUrl(page - 1);
            ResetList();
            await FetchListAsync(url, page - 1, true);
            return;
        }
        if (!IsRankings && _selectedTab?.Key != "popular" && DateOnly.TryParseExact(input, "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
        {
            string url = BuildUrl(0);
            ResetList();
            await FetchListAsync(url + (url.Contains('?') ? "&" : "?") + "seek=" + input, 0, true);
            return;
        }
        StatusText = "请输入正整数页码。首页、订阅和搜索也可输入 YYYY-MM-DD 日期。";
    }

    internal void FavoriteFromCard(EhGallerySummary summary)
    {
        if (_disposed || Selecting) return;
        if (summary.Gid <= 0 || string.IsNullOrWhiteSpace(summary.Token)) { StatusText = "缺少画廊链接"; return; }
        SetLocalFavorite(summary, true);
        _services.TrySaveProgress(out _);
        _host.RefreshFavoriteBadges(new HashSet<long> { summary.Gid });
        StatusText = "已加入本地收藏";
    }

    internal void ReviewFromCard(long gid)
    {
        if (_disposed || Selecting || _host is not ShellViewModel shell) return;
        if (shell.Library.TryGetAnyLocalCopy(gid, out var item) && item != null && !item.Info.IsQueuedDownload)
            shell.Library.Deletion.Request(item.Info);
        else StatusText = "没有可删除的本地副本";
    }

    internal async Task ShowTagsAsync(EhGallerySummary summary)
    {
        if (_disposed || Selecting) return;
        int request = ++_tagRequest;
        CardTagTitle = "正在读取标签…";
        CardTags = [];
        var tags = summary.Tags.ToArray();
        if (tags.Length == 0) tags = _services.Works.Get(summary.Gid.ToString())?.Metadata?.Tags ?? [];
        if (tags.Length == 0 && !IsLocalFavorites)
        {
            var page = new EhGalleryListPage();
            page.Items.Add(summary);
            try
            {
                await _services.Online.FillFilterMetadataAsync(page, [], _displayLifetime.Token, requireTags: true);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                if (request == _tagRequest && !_disposed) CardTagTitle = e.Message;
                return;
            }
            if (_disposed || request != _tagRequest) return;
            tags = summary.Tags.ToArray();
        }
        _cardSite = summary.Site ?? _host.Site;
        CardTags = tags.Order(StringComparer.OrdinalIgnoreCase).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(term => new TagLookupItem(term, _services.TagTranslation.Database?.Tags.GetValueOrDefault(term) ?? "")).ToArray();
        CardTagTitle = tags.Length > 0 ? summary.Title : "没有可用标签";
    }

    private EhSite _cardSite;

    [RelayCommand]
    private void CloseCardTags()
    {
        _tagRequest++;
        CardTagTitle = "";
        CardTags = [];
    }

    [RelayCommand]
    private void SearchCardTag(TagLookupItem? tag)
    {
        if (tag == null) return;
        CloseCardTags();
        _host.SearchOnline(_cardSite, new() { Mode = EhSearchMode.Tag, Query = tag.Term, AdvancedEnabled = false });
    }

    private void UpdateLayers()
    {
        OnPropertyChanged(nameof(TagStackText));
        OnPropertyChanged(nameof(HasTagLayers));
    }

    private void ClearLayers()
    {
        if (_tagTerms.Count == 0) return;
        _tagTerms.Clear();
        _tagSite = null;
        UpdateLayers();
    }

    private static string ExactTag(string term)
    {
        int split = term.IndexOf(':');
        return split < 0 ? term : term[..(split + 1)] + "\"" + term[(split + 1)..].Replace("\"", "") + "$\"";
    }

    private void RunLayers()
    {
        UpdateLayers();
        var request = _tagTerms.Count == 1
            ? new EhSearchRequest { Mode = EhSearchMode.Tag, Query = _tagTerms[0], AdvancedEnabled = false }
            : new EhSearchRequest { Query = string.Join(" ", _tagTerms.Select(ExactTag)), AdvancedEnabled = false };
        ExecuteLinkedSearch(_tagSite ?? _host.Site, request);
    }

    public bool TryPopTag()
    {
        if (_disposed || _tagTerms.Count == 0 || Selecting) return false;
        _tagTerms.RemoveAt(_tagTerms.Count - 1);
        if (_tagTerms.Count > 0) RunLayers();
        else
        {
            UpdateLayers();
            _ = ClearSearchAsync();
        }
        return true;
    }

    [RelayCommand] private void UndoTag() => TryPopTag();

    partial void OnTagGroupChanged(string value)
    {
        if (!string.IsNullOrEmpty(value)) LookupTags();
    }

    [RelayCommand]
    private void PickTag(TagLookupItem? tag)
    {
        if (tag == null) return;
        PickedTags = PickedTags.Contains(tag) ? PickedTags.Where(t => t != tag).ToArray() : [.. PickedTags, tag];
    }

    [RelayCommand]
    private void ApplyTags()
    {
        if (PickedTags.Length == 0) return;
        Query = (Query.Trim() + " " + string.Join(" ", PickedTags.Select(t => ExactTag(t.Term)))).Trim();
        SelectedSearchMode = SearchModes[0];
        PickedTags = [];
        ShowTagLookup = false;
    }

    private CancellationTokenSource? _suggest;
    private async Task SuggestAsync(string input)
    {
        _suggest?.Cancel();
        Suggestions = [];
        if (_disposed || input.Length == 0 || input.Length > 200 || IsFavorites) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_displayLifetime.Token);
        _suggest = stop;
        try
        {
            await Task.Delay(180, stop.Token);
            var recent = _services.Settings.SearchHistory.Where(t => t.Contains(input, StringComparison.OrdinalIgnoreCase)).Take(4).ToArray();
            var token = stop.Token;
            var results = await Task.Run(() =>
            {
                var choices = new List<string>(recent);
                if (_services.TagTranslation.Database is { } db)
                foreach (var (term, name) in db.Tags)
                {
                    token.ThrowIfCancellationRequested();
                    if (term.Contains(input, StringComparison.OrdinalIgnoreCase) || name.Contains(input, StringComparison.OrdinalIgnoreCase))
                        choices.Add(ExactTag(term));
                    if (choices.Count >= 8) break;
                }
                return choices.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }, token);
            if (!stop.IsCancellationRequested) Suggestions = results;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _services.Log.Warn("Tag suggestions failed", e); }
        finally { if (_suggest == stop) _suggest = null; }
    }

    internal void DismissSuggestions()
    {
        _suggest?.Cancel();
        Suggestions = [];
    }

    [RelayCommand]
    private void DeleteHistory(string? query)
    {
        if (_disposed || query == null || !_services.Settings.SearchHistory.Remove(query)) return;
        _services.TrySaveSettings(out _);
        ReloadSearchHistory();
        DismissSuggestions();
    }
}
