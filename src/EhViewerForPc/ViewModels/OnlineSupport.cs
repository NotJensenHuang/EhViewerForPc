using System.Diagnostics;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Download;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

/// <summary>Navigation/action surface a gallery listing needs from the shell.</summary>
public interface IOnlineHost
{
    EhSite Site { get; }
    event EventHandler? LocalStateChanged;

    void OpenGallery(EhGallerySummary summary);

    void ReadOnline(EhGallerySummary summary, int? page = null, string? pageHash = null);

    void SearchOnline(EhSite site, EhSearchRequest request);
    void OpenMyTags(EhSite site, string term = "");
    void HideTagLocally(string term);
    void RefreshFavoriteBadges(IReadOnlySet<long> gids, bool? cloud = null);

    Task PrepareCoverSearchAsync(RemoteImageRequest cover, long gid);

    Task DownloadAsync(EhGallerySummary summary);

    Task DownloadDetailsAsync(EhGalleryDetails details, ImageQuality quality);

    void SearchTag(string query);

    void ShowDownloads();

    void Notify(string message);

    void OpenExternal(string url);

    /// <summary>True when the local library already holds this gallery id.</summary>
    bool HasLocalCopy(long gid, bool requireComplete = true);

    /// <summary>Opens the local copy in the reader; false when there is none.</summary>
    bool OpenLocal(long gid, bool allowIncomplete = false);
}

/// <summary>Online reading request: which gallery, at which image size.</summary>
public sealed record OnlineReadRequest(EhGalleryDetails Details, ImageQuality Quality,
    int? InitialPageNumber = null, EhPageList? Preview = null);

public sealed record OnlineCardReadRequest(EhGallerySummary Summary, int? Page, string? PageHash);

/// <summary>Download reading request: the task and the folder snapshot to read.</summary>
public sealed record DownloadReadRequest(EhViewerForPc.Core.Download.DownloadTask Task, GalleryInfo Info);

/// <summary>
/// Plain string wrapper used by the search history / saved-search chips. Binding
/// raw strings would force a reflection binding, which is not AOT-safe.
/// </summary>
public sealed class TextItem
{
    public TextItem(string text)
    {
        Text = text;
    }

    public string Text { get; }

    public override string ToString() => Text;
}

/// <summary>One card in an online listing.</summary>
public sealed partial class OnlineGalleryItemViewModel : ObservableObject
{
    private readonly IOnlineHost _host;
    private ReadingProgress? _progress;
    private bool _isLocal;
    private bool _isLocalComplete;
    private readonly OnlineFeedViewModel? _feed;
    [ObservableProperty] private bool _selectedForBatch;
    public bool Selecting => _feed?.Selecting == true;
    internal void RefreshSelectionMode() => OnPropertyChanged(nameof(Selecting));

    public OnlineGalleryItemViewModel(EhGallerySummary summary, IImageRequest cover, IOnlineHost host, OnlineFeedViewModel? feed = null)
    {
        Summary = summary;
        CoverRequest = cover;
        _host = host;
        _feed = feed;
        CategoryBrush = new SolidColorBrush(Color.Parse(summary.CategoryColor));
        _isLocal = host.HasLocalCopy(summary.Gid, requireComplete: false);
        _isLocalComplete = host.HasLocalCopy(summary.Gid);
        LanguageText = ResolveLanguage(summary);
    }

    public EhGallerySummary Summary { get; }
    public IImageRequest CoverRequest { get; }

    [RelayCommand]
    private void Open()
    {
        if (Selecting) _feed!.ToggleItem(this);
        else _host.OpenGallery(Summary);
    }

    [RelayCommand]
    private void ReadOnline() => _host.ReadOnline(Summary);

    [RelayCommand]
    private Task Download() => _host.DownloadAsync(Summary);

    [RelayCommand]
    private void OpenInBrowser() =>
        _host.OpenExternal(EhUrls.Detail(Summary.Site ?? _host.Site, Summary.Gid, Summary.Token));

    [RelayCommand]
    private void SearchGid() => _host.SearchTag("gid:" + Summary.Gid);

    public long Gid => Summary.Gid;
    public string Title => _feed?.PreferJapanese == true && Summary.JapaneseTitle.Length > 0 ? Summary.JapaneseTitle : Summary.Title;
    public bool DetailRows => _feed?.DetailRows == true;
    public double ItemHeight => _feed?.ItemHeight ?? 352;
    public double CoverHeight => DetailRows ? ItemHeight : ItemHeight - 94;
    public double CoverWidth => DetailRows ? ItemHeight * 0.70 : double.NaN;
    public int CoverRows => DetailRows ? 5 : 1;
    public int TextColumn => DetailRows ? 1 : 0;
    public int TextSpan => DetailRows ? 1 : 2;
    [RelayCommand] private void CopyTitle() => _feed?.RequestCopy(Title);
    public string DetailCaption => string.Join(" · ", new[] { Summary.Uploader, Summary.CategoryDisplay, GidText }.Where(t => t.Length > 0));
    public bool HasFeed => _feed != null;
    internal void RefreshDisplay() => OnPropertyChanged(string.Empty);
    [RelayCommand] private Task ShowTagsAsync() => _feed?.ShowTagsAsync(Summary) ?? Task.CompletedTask;
    [RelayCommand] private void FavoriteLocal() => _feed?.FavoriteFromCard(Summary);
    [RelayCommand] private void ReviewCopy() => _feed?.ReviewFromCard(Gid);
    public string GidText => "#" + Summary.Gid;
    public string CategoryText
    {
        get
        {
            EhCategory? category = EhCategories.Parse(Summary.Category);
            return category is null ? Summary.CategoryDisplay : EhCategories.GetDisplayName(category.Value);
        }
    }
    public IBrush CategoryBrush { get; }
    public string PagesText => Summary.PagesText;

    /// <summary>Language chip shown on the cover ("中文", "英文", …), from the list tags.</summary>
    public string LanguageText { get; }

    public bool HasLanguage => LanguageText.Length > 0;

    /// <summary>True when the same gallery id exists in a local source.</summary>
    public bool IsInLocalLibrary => _isLocal;
    public string LocalLibraryLabel => _isLocalComplete ? "已在本地" : "本地缺页";

    public void RefreshLocalState()
    {
        bool value = _host.HasLocalCopy(Gid, requireComplete: false);
        bool complete = _host.HasLocalCopy(Gid);
        if (_isLocal == value && _isLocalComplete == complete) return;
        _isLocal = value;
        _isLocalComplete = complete;
        OnPropertyChanged(nameof(IsInLocalLibrary));
        OnPropertyChanged(nameof(LocalLibraryLabel));
    }

    private static string ResolveLanguage(EhGallerySummary summary)
    {
        foreach (string tag in summary.Tags)
        {
            const string prefix = "language:";
            if (!tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string name = tag[prefix.Length..].Trim();
            if (name.Length == 0) continue;

            // List tags are lower-case ("language:chinese"); the display table
            // is keyed by the canonical name ("Chinese").
            string canonical = GalleryTags.KnownLanguages
                .FirstOrDefault(l => l.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
            return GalleryTags.GetLanguageDisplayName(canonical);
        }

        return string.Empty;
    }
    public string PostedText => Summary.Posted;
    public string RatingText => Summary.RatingText;
    public string RatingLabel => HasRating ? "评分 " + RatingText : "暂无评分";
    public bool HasRating => Summary.HasRating;
    public bool HasPosted => Summary.Posted.Length > 0;

    public string MetaText
    {
        get
        {
            var parts = new List<string>(2);
            if (_feed?.ShowPageCounts != false) parts.Add(PagesText);
            if (HasPosted) parts.Add(PostedText);
            return string.Join(" · ", parts);
        }
    }

    public string ProgressText => _progress switch
    {
        null => string.Empty,
        { Completed: true } => "已读完",
        { PageNumber: > 1 } p => $"读到第 {p.PageNumber} 页",
        _ => string.Empty,
    };

    public bool HasProgress => _feed?.ShowCardProgress != false && ProgressText.Length > 0;
    public bool IsFavorite => Summary.IsCloudFavorite || _progress?.Favorite == true;
    public string FavoriteBadge => (Summary.IsCloudFavorite, _progress?.Favorite == true) switch
    {
        (true, true) => "♥ 云端和本地",
        (true, _) => "♥ 云端",
        (_, true) => "♥ 本地",
        _ => string.Empty,
    };

    public void SetCloudFavorite(bool value)
    {
        Summary.IsCloudFavorite = value;
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteBadge));
    }

    public string TooltipText
    {
        get
        {
            var lines = new List<string> { Title, $"{CategoryText} · {PagesText}" };
            if (HasLanguage) lines.Add("语言：" + LanguageText);
            if (_isLocal) lines.Add("本地库中已有该作品");
            if (Summary.Uploader.Length > 0) lines.Add("上传者：" + Summary.Uploader);
            if (HasRating) lines.Add("评分：" + RatingText);
            if (HasProgress) lines.Add(ProgressText);
            return string.Join("\n", lines);
        }
    }

    public void ApplyProgress(ReadingProgress? progress)
    {
        _progress = progress;
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteBadge));
    }
}

/// <summary>A selectable chip used for feed tabs and favourite slots.</summary>
public sealed partial class FeedOption : ObservableObject
{
    private bool _isActive;
    private string _label;

    public FeedOption(string key, string label)
    {
        Key = key;
        _label = label;
    }

    public string Key { get; }

    public string Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

/// <summary>Category checkbox with the site's colour coding.</summary>
public sealed partial class CategoryToggle : ObservableObject
{
    private bool _isEnabled = true;

    public CategoryToggle(EhCategory category, bool enabled)
    {
        Category = category;
        Label = EhCategories.GetDisplayName(category);
        _isEnabled = enabled;
        Brush = new SolidColorBrush(Color.Parse(EhCategories.GetColor(category)));
    }

    public EhCategory Category { get; }
    public string Label { get; }
    public IBrush Brush { get; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }
}

public sealed class TagChip
{
    public string Definition { get; init; } = "";
    public string Tooltip => Definition.Length == 0 ? Term : Term + Environment.NewLine + Definition;
    public required string Display { get; init; }
    public required string Term { get; init; }
    public bool IsNamespace { get; init; }
    public string NamespaceLabel { get; init; } = string.Empty;
    public System.Windows.Input.ICommand? Command { get; init; }
    public IRelayCommand? ManageCommand { get; init; }
    public IRelayCommand? HideCommand { get; init; }
    public bool HasOnlineActions => ManageCommand != null;
}

/// <summary>One comment row; voting is delegated to the detail view model.</summary>
public sealed partial class CommentItemViewModel : ObservableObject
{
    private readonly OnlineGalleryViewModel _owner;

    public CommentItemViewModel(EhComment comment, OnlineGalleryViewModel owner)
    {
        Comment = comment;
        _owner = owner;
        PreviewLinks = comment.Parts.Select(p => p.Image).OfType<Uri>()
            .Where(u => u is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } &&
                (u.Host is "ehgt.org" or "s.exhentai.org" || u.Host.EndsWith(".ehgt.org", StringComparison.OrdinalIgnoreCase)))
            .Distinct().ToArray();
    }

    public Uri[] PreviewLinks { get; }
    [ObservableProperty] private IImageRequest? _commentImage;
    private int _imageIndex;
    public string PreviewLabel => CommentImage == null ? "查看评论图片" : _imageIndex < PreviewLinks.Length ? "下一张图片" : "收起图片";
    [RelayCommand]
    private void PreviewImage()
    {
        if (_imageIndex < PreviewLinks.Length) CommentImage = _owner.CommentImageRequest(PreviewLinks[_imageIndex++]);
        else
        {
            _imageIndex = 0;
            CommentImage = null;
        }
        OnPropertyChanged(nameof(PreviewLabel));
    }

    public EhComment Comment { get; }
    public long Id => Comment.Id;
    public string User => Comment.User.Length > 0 ? Comment.User : "匿名";
    public string PostedText => Comment.EditedAt.Length > 0
        ? $"{Comment.PostedText} · 编辑于 {Comment.EditedAt}"
        : Comment.IsEdited ? Comment.PostedText + " · 已编辑" : Comment.PostedText;
    public string ScoreText => Comment.ScoreText;
    public string Text => Comment.Text;
    public string CopyText()
    {
        var targets = Comment.Parts.Where(p => p.Link != null).Select(p => p.Link!.AbsoluteUri)
            .Where(url => !Text.Contains(url, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);
        string links = string.Join(Environment.NewLine, targets);
        return links.Length == 0 ? Text : Text + Environment.NewLine + links;
    }
    public bool IsUploader => Comment.IsUploader;
    public bool IsEdited => Comment.IsEdited;
    public string VoteDetail => Comment.VoteDetail;
    public bool HasVoteDetail => Comment.VoteDetail.Length > 0;
    public bool CanVoteUp => _owner.CanInteract && Comment.Id > 0 && Comment.CanVoteUp;
    public bool CanVoteDown => _owner.CanInteract && Comment.Id > 0 && Comment.CanVoteDown;
    public string UpText => Comment.Vote == 1 ? "撤销赞成" : "赞成";
    public string DownText => Comment.Vote == -1 ? "撤销反对" : "反对";
    public bool CanEdit => _owner.CanInteract && Comment.Id > 0 && Comment.CanEdit;
    public bool CanBlock => !Comment.CanEdit && !string.IsNullOrWhiteSpace(Comment.User);

    [RelayCommand]
    private void BlockUser() => _owner.BlockCommentUser(this);
    public string UploaderBadge => Comment.IsUploader ? "上传者" : string.Empty;

    [RelayCommand]
    private Task VoteUp() => _owner.VoteCommentAsync(this, 1);

    [RelayCommand]
    private Task VoteDown() => _owner.VoteCommentAsync(this, -1);

    [RelayCommand]
    private Task EditAsync() => _owner.StartEditCommentAsync(this);

    [RelayCommand]
    private void OpenLink(Uri link) => _owner.OpenCommentLink(link);

    public void ApplyVote(EhCommentActionResult result)
    {
        Comment.Score = result.Score;
        Comment.Vote = result.Vote;
        Comment.VoteDetail = result.VoteDetail;
        OnPropertyChanged(nameof(ScoreText));
        OnPropertyChanged(nameof(UpText));
        OnPropertyChanged(nameof(DownText));
        OnPropertyChanged(nameof(VoteDetail));
        OnPropertyChanged(nameof(HasVoteDetail));
    }
}

/// <summary>Live view over one queued download (the engine raises change events).</summary>
public sealed partial class DownloadTaskViewModel : ObservableObject
{
    private readonly DownloadsViewModel _owner;

    public DownloadTaskViewModel(DownloadTask task, DownloadsViewModel owner)
    {
        Task = task;
        _owner = owner;
    }

    public DownloadTask Task { get; }

    /// <summary>下载页维护：卡片当前位于「画廊不可用」集合，避免每次同步扫描列表。</summary>
    internal bool InUnavailable { get; set; }

    [RelayCommand]
    private System.Threading.Tasks.Task PauseAsync() => _owner.PauseTask(this);

    [RelayCommand]
    private System.Threading.Tasks.Task ResumeAsync() => _owner.ResumeTask(this);

    [RelayCommand]
    private System.Threading.Tasks.Task RemoveAsync() => _owner.RemoveTask(this);

    [RelayCommand]
    private System.Threading.Tasks.Task UnmarkUnavailableAsync() => _owner.UnmarkUnavailable(this);

    [RelayCommand]
    private void OpenFolder() => _owner.OpenTaskFolder(this);

    [RelayCommand(CanExecute = nameof(CanDeleteFiles))]
    private System.Threading.Tasks.Task DeleteFilesAsync() { ConfirmDelete = false; return _owner.RemoveWithFiles(this); }
    [ObservableProperty] private bool _confirmDelete;
    public bool CanDeleteFiles => !Task.FillMissingOnly;
    [RelayCommand(CanExecute = nameof(CanDeleteFiles))] private void RequestDelete() => ConfirmDelete = true;
    [RelayCommand] private void CancelDelete() => ConfirmDelete = false;
    [RelayCommand] private Task ReadAsync() => _owner.ReadTaskCommand.ExecuteAsync(this);

    public string Title => Task.DisplayTitle;
    public string GidText => "#" + Task.Gid;
    public string StateText => Task.StateText;
    public string ProgressText => Task.ProgressText;
    public double Progress => Task.Progress;
    public string SizeText => Task.SizeText;
    public string SpeedText => Task.State == DownloadState.Running ? DownloadTask.FormatSize((long)Task.BytesPerSecond) + "/s" : "—";
    public string Message => Task.Message;
    public string Label => Task.Label;

    /// <summary>失败页的构成：损坏页有文件需要替换，缺失页需要新增。分开写，
    /// 避免把「文件在但截断」报成缺页。</summary>
    public string DamageText
    {
        get
        {
            int total = Task.FailedPages.Count;
            if (total == 0) return string.Empty;
            int corrupt = Task.CorruptPages.Count;
            return corrupt == 0
                ? $"{total} 页缺失"
                : $"{Math.Max(0, total - corrupt)} 页缺失 · {corrupt} 页损坏";
        }
    }

    public bool HasDamage => Task.FailedPages.Count > 0;

    /// <summary>具体是哪几页：卡片只写数量，页号放在提示里，省得用户去猜。</summary>
    public string DamageDetail
    {
        get
        {
            if (Task.FailedPages.Count == 0) return string.Empty;
            var corrupt = Task.CorruptPages.ToHashSet();
            string pages = string.Join("、", Task.FailedPages.Take(24)
                .Select(page => corrupt.Contains(page) ? $"第 {page} 页损坏" : $"第 {page} 页缺失"));
            return Task.FailedPages.Count > 24 ? $"{pages} 等 {Task.FailedPages.Count} 页" : pages;
        }
    }

    public string QualityText => Task.Quality == ImageQuality.Original ? (Task.ResampledPages.Count > 0 ? $"原图（{Task.ResampledPages.Count} 页回退压缩图）" : "原图") : $"压缩图 {Task.ResampledWidth}px";
    public string FolderPath => Task.FolderPath;

    public bool IsRunning => Task.State == DownloadState.Running;
    public bool IsPending => Task.State == DownloadState.Pending;
    public bool IsPaused => Task.State == DownloadState.Paused;
    public bool IsFailed => Task.State == DownloadState.Failed;
    public bool IsCompleted => Task.State == DownloadState.Completed;
    public bool HasDownloadedPages => Task.DownloadedPages > 0;

    /// <summary>Reading is offered whenever the task folder already holds valid
    /// pages, even if the persisted counter has not caught up yet.</summary>
    public bool CanRead => HasDownloadedPages ||
                           (Task.FolderPath.Length > 0 && Directory.Exists(Task.FolderPath));

    public string ReadHint => CanRead ? "阅读该任务目录中已完成的页面" : "尚无已完成的页面";
    public bool CanPause => Task.State is DownloadState.Running or DownloadState.Pending;
    public bool CanResume => Task.State is DownloadState.Paused or DownloadState.Failed;
    public bool HasMessage => Task.Message.Length > 0;

    public string StateBadgeColor => Task.State switch
    {
        DownloadState.Completed => "#5AD1A0",
        DownloadState.Failed => "#FF6B81",
        DownloadState.Running => "#FF6B81",
        DownloadState.Paused => "#F2C46D",
        _ => "#9AA3B2",
    };

    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        DeleteFilesCommand.NotifyCanExecuteChanged();
        RequestDeleteCommand.NotifyCanExecuteChanged();
        if (!CanDeleteFiles) ConfirmDelete = false;
    }
}

public sealed partial class DownloadArchiveViewModel
{
    private readonly DownloadsViewModel _owner;

    public DownloadArchiveViewModel(DownloadArchiveEntry entry, DownloadsViewModel owner)
    {
        Entry = entry;
        _owner = owner;
    }

    [RelayCommand]
    private void OpenFolder() => _owner.OpenArchiveFolder(this);

    public DownloadArchiveEntry Entry { get; }
    public string Title => Entry.DisplayTitle;
    public string GidText => "#" + Entry.Gid;
    public string Category => Entry.Category;
    public string PagesText => Entry.PageCount > 0 ? $"{Entry.PageCount} 页" : "—";
    public string SizeText => Entry.SizeText;
    public string FinishedText => Entry.FinishedText;
    public string FolderPath => Entry.FolderPath;
}
