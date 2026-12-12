using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using EhViewerForPc.Core.Download;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

/// <summary>Seed values for the favourite dialog (read-only snapshot).</summary>
public sealed record FavoriteDraft(bool IsFavorite, int Slot, string Note);

/// <summary>
/// Online gallery detail: metadata, tags, favourite slot, rating, comments and
/// the entry points that matter — read online, download, torrents and archive.
/// </summary>
public sealed partial class OnlineGalleryViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly AppServices _services;
    private readonly IOnlineHost _host;
    private readonly EhGallerySummary _summary;
    private IReadOnlyList<FeedOption> _qualityOptions = [];
    private EhGalleryDetails? _details;
    private bool _loading;
    private string _statusText = "载入中…";
    private IImageRequest? _coverRequest;
    private bool _isFavorite;
    private int _favoriteSlot = -1;
    private string _favoriteNote = string.Empty;
    private bool _favoriteBusy;
    private bool _favoriteNeedsCheck;
    private FeedOption? _selectedSlot;
    private FeedOption _selectedQuality = new("orig", "原图");

    private double _myRating;
    private double? _selectedStars;
    private string _ratingStatus = string.Empty;
    private string _commentText = string.Empty;
    private string _commentStatus = string.Empty;
    private bool _postingComment;
    private bool _loadingComments;
    private long? _editingCommentId;
    private bool _fetchingOriginal;
    private bool _voting;
    private string _draft = string.Empty;

    public OnlineGalleryViewModel(AppServices services, IOnlineHost host, EhGallerySummary summary)
    {
        _services = services;
        _host = host;
        _summary = summary;
        Presentation = new(services, term => TagSearchRequested?.Invoke(this, term))
        {
            EnableCoverZoom = true,
            ManageTag = term => _host.OpenMyTags(_details?.Site ?? _summary.Site ?? _host.Site, term),
            HideTag = _host.HideTagLocally,
        };
        _host.LocalStateChanged += OnWorkStateChanged;
        _services.GalleryPreferencesChanged += OnGalleryPreferencesChanged;
        _services.Downloads.Changed += OnWorkStateChanged;

        RebuildFavoriteSlots();
        RebuildQualityOptions();

        Title = summary.Title;
        if (summary.ThumbUrl.Length > 0)
        {
            _coverRequest = _services.OnlineImages.CreateThumbnailRequest(summary.ThumbUrl, "work:" + summary.Gid, summary.Site);
        }
        Presentation.Apply(new WorkRecord { WorkId = summary.Gid.ToString(), Gid = summary.Gid, Title = summary.Title, PageCount = summary.Pages }, _coverRequest, fallbackTags: summary.Tags);
    }

    public event EventHandler<OnlineReadRequest>? ReadRequested;

    public event EventHandler<string>? TagSearchRequested;

    public event EventHandler<EhGalleryDetails>? TorrentsRequested;

    public event EventHandler<EhGalleryDetails>? ArchiveRequested;

    /// <summary>Raised after a favourite change so the favourites feed can reload.</summary>
    public event EventHandler? FavoriteChanged;

    public GalleryDetailsViewModel Presentation { get; }
    public ObservableCollection<TagChip> Tags => Presentation.Tags;
    public ObservableCollection<FeedOption> FavoriteSlots { get; } = [];
    public ObservableCollection<CommentItemViewModel> Comments { get; } = [];

    public EhGallerySummary Summary => _summary;

    /// <summary>Loaded detail page; null until <see cref="InitializeAsync"/> finishes.</summary>
    public EhGalleryDetails? Details => _details;
    public long Gid => _summary.Gid;
    public string GidText => "#" + _summary.Gid;
    public string Url => EhUrls.Detail(_summary.Site ?? _services.Online.Site, _summary.Gid, _summary.Token);

    public string Title { get; private set; }
    public string JapaneseTitle => _details?.JapaneseTitle ?? string.Empty;
    public bool HasJapaneseTitle => JapaneseTitle.Length > 0 && JapaneseTitle != Title;

    public IImageRequest? CoverRequest
    {
        get => _coverRequest;
        private set
        {
            if (SetProperty(ref _coverRequest, value)) OnPropertyChanged(nameof(CanSearchCover));
        }
    }

    public bool IsLoading
    {
        get => _loading;
        private set { SetProperty(ref _loading, value); Presentation.IsLoading = value; }
    }

    public string StatusText
    {
        get => _statusText;
        private set { SetProperty(ref _statusText, value); Presentation.StatusText = value; }
    }

    public bool IsSignedIn => _services.Online.IsSignedIn;
    public int DefaultFavoriteSlot => _services.Settings.Online.DefaultFavoriteSlot;

    /// <summary>API identity is only present for signed-in users.</summary>
    public bool CanInteract => _details?.CanUseApi == true;

    public string CategoryText => _details?.Category ?? _summary.CategoryDisplay;
    public IBrush CategoryBrush => new SolidColorBrush(Color.Parse(_details?.CategoryColor ?? _summary.CategoryColor));
    public string PagesText => (_details?.Pages ?? _summary.Pages) is int pages and > 0 ? $"{pages} 页" : "—";
    public string RatingText => _details is { Rating: > 0 } d ? d.Rating.ToString("F2") : _summary.RatingText;
    public string RatingCountText => _details is { RatingCount: > 0 } d ? $"{d.RatingCount} 人评分" : string.Empty;
    public string PostedText => _details?.Posted ?? _summary.Posted;
    public string UploaderText => _details?.Uploader ?? _summary.Uploader;
    public string FileSizeText => _details?.FileSize ?? "—";
    public string LanguageText => _details?.Language ?? "—";
    public string VisibleText => _details?.Visible ?? "—";
    public string ParentText => _details?.Parent ?? "—";
    public string TorrentText => _details is { TorrentCount: > 0 } d ? $"种子 ({d.TorrentCount})" : "种子";
    public bool HasTorrents => _details is { TorrentCount: > 0 };
    public bool HasArchive => (_details?.ArchiveUrl.Length ?? 0) > 0;
    public string FavoriteCountText => _details is { Favorited.Length: > 0 } d ? d.Favorited : string.Empty;

    /// <summary>True when the local library already holds this gallery id.</summary>
    public bool IsInLocalLibrary => _host.HasLocalCopy(_summary.Gid);

    public string DownloadButtonText => _services.Downloads.FindTask(Gid)?.State switch
    {
        DownloadState.Completed => "已下载", DownloadState.Running => "下载中", DownloadState.Pending => "等待下载",
        DownloadState.Paused => "继续下载", DownloadState.Failed => "重试下载", _ => "下载"
    };
    public bool CanDownload => _details is not null && _services.Downloads.FindTask(Gid)?.State is not (DownloadState.Completed or DownloadState.Running or DownloadState.Pending);
    private bool _disposed;
    private void OnWorkStateChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(IsInLocalLibrary)); OnPropertyChanged(nameof(HasPartialLocalCopy));
        OnPropertyChanged(nameof(LocalFavoriteText));
        OnPropertyChanged(nameof(ReadButtonText)); OnPropertyChanged(nameof(DownloadButtonText)); OnPropertyChanged(nameof(CanDownload));
    }, DispatcherPriority.Background);

    public bool HasPartialLocalCopy => !IsInLocalLibrary && _host.HasLocalCopy(_summary.Gid, false);

    public bool HasFavoriteCount => FavoriteCountText.Length > 0;

    /// <summary>The primary button reads local when the work is already on disk.</summary>
    public string ReadButtonText => IsInLocalLibrary ? "本地阅读" : "在线阅读";

    /// <summary>Image size used by both the reader and the download of this gallery.</summary>
    public IReadOnlyList<FeedOption> QualityOptions => _qualityOptions;

    public FeedOption SelectedQuality
    {
        get => _selectedQuality;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedQuality)) return;
            _selectedQuality = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(QualityHint));

            // Remember the choice: it is the default for the next gallery too.
            ImageQuality quality = IsOriginalQuality ? ImageQuality.Original : ImageQuality.Resampled;
            _services.Settings.ImageQuality = quality;
            if (!IsOriginalQuality && int.TryParse(value.Key.AsSpan(3), out int width)) _services.Settings.ResampledWidth = width;
            _services.TrySaveSettings(out _);
        }
    }

    public bool IsOriginalQuality => _selectedQuality.Key == "orig";

    public string QualityHint => IsOriginalQuality
        ? (_services.Online.IsSignedIn
            ? "原图：每页单独解析，画质最好、流量最大"
            : "原图需要登录；未登录时会自动改用站点压缩图")
        : $"请求宽度 {_services.Settings.ResampledWidth}px 的站点压缩图；实际尺寸受站点权限及源图影响";

    private void RebuildQualityOptions()
    {
        _qualityOptions = new[] { new FeedOption("orig", "原图") }
            .Concat(new[] { 780, 980, 1280, 1600, 2400 }.Select(w => new FeedOption("res" + w, "压缩图 " + w + "px"))).ToArray();
        string key = _services.Settings.ImageQuality == ImageQuality.Original ? "orig" : "res" + _services.Settings.ResampledWidth;
        _selectedQuality = _qualityOptions.First(o => o.Key == key);
        _selectedQuality.IsActive = true;
    }

    public string MetaLine
    {
        get
        {
            var parts = new List<string> { CategoryText, PagesText };
            if (RatingText != "—") parts.Add("★ " + RatingText);
            if (PostedText.Length > 0) parts.Add(PostedText);
            if (FileSizeText != "—") parts.Add(FileSizeText);
            return string.Join(" · ", parts);
        }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        private set
        {
            if (SetProperty(ref _isFavorite, value))
            {
                OnPropertyChanged(nameof(FavoriteText));
                OnPropertyChanged(nameof(FavoriteSlotText));
                OnPropertyChanged(nameof(HasFavoriteSlotText));
            }
        }
    }

    public string FavoriteText => _isFavorite ? "已云端收藏" : "云端收藏";

    /// <summary>Category shown next to the favourite button; never a guessed slot.</summary>
    public string FavoriteSlotText => !_isFavorite
        ? string.Empty
        : _favoriteSlot >= 0
            ? _services.Settings.Account.FavoriteSlotName(_favoriteSlot)
            : "分类待核实";

    public bool HasFavoriteSlotText => FavoriteSlotText.Length > 0;

    /// <summary>True while a favourite change is in flight; blocks duplicate submits.</summary>
    public bool FavoriteBusy
    {
        get => _favoriteBusy;
        private set
        {
            if (SetProperty(ref _favoriteBusy, value))
            {
                OnPropertyChanged(nameof(CanChangeFavorite));
                OnPropertyChanged(nameof(CanOpenFavoriteDialog));
            }
        }
    }

    /// <summary>True after an unverifiable submit; offers an explicit re-check.</summary>
    public bool FavoriteNeedsCheck
    {
        get => _favoriteNeedsCheck;
        private set => SetProperty(ref _favoriteNeedsCheck, value);
    }

    public bool CanChangeFavorite => IsSignedIn && _details is not null && !FavoriteBusy;

    /// <summary>
    /// Whether the favourite dialog may be opened. Deliberately independent of
    /// the sign-in state: a signed-out click must produce an explanation
    /// instead of a permanently greyed-out button.
    /// </summary>
    public bool CanOpenFavoriteDialog => _details is not null && !FavoriteBusy;

    /// <summary>Explains the sign-in requirement without opening the dialog.</summary>
    public void NotifySignInRequired() => _host.Notify("云端收藏需要先登录 E-Hentai 账号");

    /// <summary>Real categories only (0–9), used by the confirmation dialog.</summary>
    public IReadOnlyList<FeedOption> FavoriteCategories => FavoriteSlots
        .Where(o => o.Key.Length > 0 && char.IsDigit(o.Key[0]))
        .ToArray();

    /// <summary>Display-only selection. Changing it never submits anything.</summary>
    public FeedOption? SelectedSlot
    {
        get => _selectedSlot;
        private set
        {
            if (ReferenceEquals(value, _selectedSlot)) return;
            _selectedSlot = value;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<double> StarOptions { get; } = [0.5, 1, 1.5, 2, 2.5, 3, 3.5, 4, 4.5, 5];

    public double? SelectedStars
    {
        get => _selectedStars;
        set
        {
            if (SetProperty(ref _selectedStars, value)) OnPropertyChanged(nameof(HasSelectedStars));
        }
    }

    public bool HasSelectedStars => SelectedStars.HasValue;
    public double MyRating => _myRating;
    public string MyRatingText => _myRating <= 0 ? "本次未评分" : $"已评 {_myRating:0.#} 星";

    public string RatingStatus
    {
        get => _ratingStatus;
        private set
        {
            if (SetProperty(ref _ratingStatus, value)) OnPropertyChanged(nameof(HasRatingStatus));
        }
    }

    public bool HasRatingStatus => _ratingStatus.Length > 0;

    public string CommentText
    {
        get => _commentText;
        set => SetProperty(ref _commentText, value);
    }

    public string CommentStatus
    {
        get => _commentStatus;
        private set => SetProperty(ref _commentStatus, value);
    }

    public bool PostingComment
    {
        get => _postingComment;
        private set
        {
            if (SetProperty(ref _postingComment, value)) NotifyCommentState();
        }
    }

    public bool LoadingComments
    {
        get => _loadingComments;
        private set
        {
            if (SetProperty(ref _loadingComments, value)) NotifyCommentState();
        }
    }

    public bool ShowGalleryComments => _services.Settings.Online.ShowGalleryComments;
    public bool ShowGalleryRating => _services.Settings.Online.ShowGalleryRating;
    public bool CommentBoxEnabled => ShowGalleryComments && !PostingComment && !_fetchingOriginal;
    public bool CanRefreshComments => CommentBoxEnabled && !LoadingComments && !_voting;
    public bool CanPostComment => IsSignedIn && CanRefreshComments && (IsEditingComment || _details?.CanPostComment == true);

    private void NotifyCommentState()
    {
        OnPropertyChanged(nameof(CommentBoxEnabled));
        OnPropertyChanged(nameof(CanRefreshComments));
        OnPropertyChanged(nameof(CanPostComment));
    }

    private int _blockedCount;
    public string CommentHeader => _blockedCount > 0 ? $"评论（{Comments.Count}）· 已屏蔽 {_blockedCount} 条" :
        Comments.Count > 0 ? $"评论（{Comments.Count}）" : "评论";

    public bool IsEditingComment => _editingCommentId is not null;

    public string CommentSubmitText => IsEditingComment ? "保存修改" : "发布评论";

    public bool HasComments => Comments.Count > 0;
    public string EmptyCommentText => _blockedCount > 0 ? "已加载的评论均已屏蔽，可在设置的“浏览”中解除" : "还没有评论";

    public bool HasMoreComments => _details?.HasMoreComments == true;

    public async Task InitializeAsync()
    {
        IsLoading = true;
        StatusText = "载入画廊详情…";
        try
        {
            EhGalleryDetails details = await _services.Online
                .GetDetailsAsync(_summary.Gid, _summary.Token, _lifetime.Token, _summary.Site)
                .ConfigureAwait(true);

            ApplyDetails(details);
            if (!_disposed && _services.Settings.Online.RememberVisits)
            {
                _services.Progress.RecordVisit(details.Gid.ToString());
                _services.TrySaveProgress(out _);
            }

            int slot = -1;
            if (IsSignedIn && details.IsFavorited)
            {
                slot = ResolveFavoriteSlot(details);
                if (slot < 0)
                {
                    // #favoritelink proves the state but not the slot; the popup
                    // names the selected one and carries the stored note.
                    EhFavoritePopup? popup = await _services.Online
                        .GetFavoritePopupAsync(_summary.Gid, _summary.Token, _lifetime.Token, _summary.Site)
                        .ConfigureAwait(true);
                    if (popup is not null)
                    {
                        slot = popup.Slot;
                        _favoriteNote = popup.Note;
                    }
                }
            }

            SetFavoriteState(details.IsFavorited, slot);

        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is EhException or HttpRequestException)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    internal void ApplyDetails(EhGalleryDetails details)
    {
        _details = details;
        OnPropertyChanged(nameof(HasDetails));
        ResetPreviews(details);
        OnWorkStateChanged(this, EventArgs.Empty);
        Title = details.DisplayTitle.Length > 0 ? details.DisplayTitle : _summary.Title;
        StatusText = string.Empty;
        _myRating = 0;
        SelectedStars = null;
        OnPropertyChanged(nameof(MyRating));
        OnPropertyChanged(nameof(MyRatingText));
        RatingStatus = string.Empty;
        CommentStatus = string.Empty;

        if (details.ThumbUrl.Length > 0)
        {
            CoverRequest = _services.OnlineImages.CreateThumbnailRequest(details.ThumbUrl, "work:" + details.Gid, details.Site);
        }

        BuildMetadata(details);
        SetFavoriteState(details.IsFavorited, details.FavoriteSlot);
        RebuildComments(details.Comments);
        RaiseMetadata();
    }

    private void OnGalleryPreferencesChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(ShowGalleryComments));
        OnPropertyChanged(nameof(ShowGalleryRating));
        if (_details is { } details)
        {
            if (_ratingVisible != ShowGalleryRating) BuildMetadata(details, persist: false);
            else RebuildComments(details.Comments);
        }
        NotifyCommentState();
    }

    internal void BlockCommentUser(CommentItemViewModel item)
    {
        if (_disposed || !CanRefreshComments || !item.CanBlock || !Comments.Contains(item)) return;
        if (_services.SetCommentUserBlocked(item.Comment.User, true))
            CommentStatus = $"已屏蔽 {item.User}，可在设置的“浏览”中解除";
    }

    private void RebuildComments(IEnumerable<EhComment> comments)
    {
        Comments.Clear();
        _blockedCount = 0;
        var blocked = _services.Settings.Online.BlockedCommentUsers;
        foreach (EhComment comment in comments)
        {
            if (!ShowGalleryComments) break;
            if (blocked.Contains(comment.User))
            {
                _blockedCount++;
                continue;
            }
            comment.IsUploader = comment.User.Length > 0 &&
                                 string.Equals(comment.User, _details?.Uploader, StringComparison.OrdinalIgnoreCase);
            Comments.Add(new CommentItemViewModel(comment, this));
        }

        OnPropertyChanged(nameof(HasComments));
        OnPropertyChanged(nameof(EmptyCommentText));
        OnPropertyChanged(nameof(CommentHeader));
        OnPropertyChanged(nameof(HasMoreComments));
    }

    /// <summary>
    /// Applies the favourite state parsed from the detail page. A favourited
    /// gallery whose slot could not be resolved is shown as "已收藏（分类未知）"
    /// instead of pretending it is not favourited.
    /// </summary>
    private void SetFavoriteState(bool favorited, int slot)
    {
        if (favorited && slot < 0) slot = -2;

        _favoriteSlot = slot;
        IsFavorite = favorited;
        OnPropertyChanged(nameof(FavoriteSlotText));
        OnPropertyChanged(nameof(HasFavoriteSlotText));

        // The "unknown slot" pseudo-option only exists after a rebuild.
        if (slot == -2 && FavoriteSlots.All(o => o.Key != "-2"))
        {
            RebuildFavoriteSlots();
            return;
        }

        FeedOption? option = slot >= 0
            ? FavoriteSlots.FirstOrDefault(o => o.Key == slot.ToString())
            : slot == -2
                ? FavoriteSlots.FirstOrDefault(o => o.Key == "-2")
                : null;

        if (_selectedSlot is not null) _selectedSlot.IsActive = false;
        SelectedSlot = option;
        if (option is not null) option.IsActive = true;
    }

    /// <summary>Maps the slot name shown on the detail page to its index.</summary>
    private int ResolveFavoriteSlot(EhGalleryDetails details)
    {
        if (details.FavoriteSlot >= 0) return details.FavoriteSlot;

        string name = details.FavoriteName.Trim();
        if (name.Length == 0) return -1;

        for (int index = 0; index < 10; index++)
        {
            if (string.Equals(_services.Settings.Account.FavoriteSlotName(index), name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        if (name.StartsWith("Favorite ", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name["Favorite ".Length..], out int parsed) && parsed is >= 0 and <= 9)
        {
            return parsed;
        }

        return -1;
    }

    /// <summary>
    /// Reads the favourite popup before the dialog opens so the draft is seeded
    /// with the real category and note. Never changes the server state.
    /// </summary>
    public async Task<FavoriteDraft?> PrepareFavoriteDraftAsync()
    {
        if (_details is null || !IsSignedIn) return null;
        FavoriteBusy = true;
        try
        {
            EhFavoritePopup? popup = await _services.Online
                .GetFavoritePopupAsync(_summary.Gid, _summary.Token, _lifetime.Token, _summary.Site)
                .ConfigureAwait(true);

            if (popup is not null)
            {
                // Only fill in a slot the detail page could not prove; an already
                // resolved slot wins, since the popup may preselect category 0
                // for a gallery that is not favourited at all.
                if (_favoriteSlot < 0 && IsFavorite) _favoriteSlot = popup.Slot;
                _favoriteNote = popup.Note;
            }

            return new FavoriteDraft(IsFavorite, _favoriteSlot, _favoriteNote);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is EhException or HttpRequestException)
        {
            StatusText = "读取收藏分类失败：" + ex.Message;
            return new FavoriteDraft(IsFavorite, _favoriteSlot, _favoriteNote);
        }
        finally
        {
            FavoriteBusy = false;
        }
    }

    /// <summary>
    /// Applies one favourite change (add/move, or remove when
    /// <paramref name="add"/> is false) and refreshes the UI from the verified
    /// server state. Never called implicitly by a selection change.
    /// </summary>
    public async Task<FavoriteUpdateResult> ApplyFavoriteAsync(int slot, bool add)
    {
        if (_details is null) return FavoriteUpdateResult.Unknown("详情尚未载入");
        if (!IsSignedIn) return new FavoriteUpdateResult(FavoriteUpdateOutcome.Rejected, "收藏需要先登录账号", false, -1, false);
        if (FavoriteBusy) return FavoriteUpdateResult.Unknown("正在提交，请稍候");

        FavoriteBusy = true;
        StatusText = add ? "正在提交收藏…" : "正在取消收藏…";
        try
        {
            FavoriteUpdateResult result = await _services.Online
                .SetFavoriteAsync(_summary.Gid, _summary.Token, slot, add, _favoriteNote, _lifetime.Token, _summary.Site)
                .ConfigureAwait(true);

            if (result.Verified)
            {
                SetFavoriteState(result.IsFavorited, result.Slot);
                FavoriteNeedsCheck = false;
            }
            else if (result.Outcome == FavoriteUpdateOutcome.Succeeded)
            {
                // The POST looked applied but the read-back failed; show the
                // intended state and say so instead of pretending it is verified.
                SetFavoriteState(add, add ? slot : -1);
                FavoriteNeedsCheck = true;
            }
            else
            {
                FavoriteNeedsCheck = result.Outcome == FavoriteUpdateOutcome.Unknown;
            }

            StatusText = result.Message;
            _host.Notify(result.Message);
            if (result.Outcome != FavoriteUpdateOutcome.Rejected) FavoriteChanged?.Invoke(this, EventArgs.Empty);
            return result;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return FavoriteUpdateResult.Unknown("已取消");
        }
        catch (Exception ex) when (ex is EhException or HttpRequestException)
        {
            StatusText = "收藏失败：" + ex.Message;
            return FavoriteUpdateResult.Unknown("收藏失败：" + ex.Message);
        }
        finally
        {
            FavoriteBusy = false;
        }
    }

    /// <summary>Read-only re-check after an unknown outcome ("重新检查").</summary>
    public async Task<FavoriteUpdateResult> CheckFavoriteStateAsync()
    {
        if (_details is null) return FavoriteUpdateResult.Unknown("详情尚未载入");
        if (FavoriteBusy) return FavoriteUpdateResult.Unknown("正在检查，请稍候");

        FavoriteBusy = true;
        StatusText = "正在检查收藏状态…";
        try
        {
            (bool Favorited, int Slot)? state = await _services.Online
                .TryReadFavoriteStateAsync(_summary.Gid, _summary.Token, _lifetime.Token, _summary.Site)
                .ConfigureAwait(true);

            if (state is not { } current)
            {
                StatusText = "无法读取收藏状态，请稍后重试";
                return FavoriteUpdateResult.Unknown(StatusText);
            }

            SetFavoriteState(current.Favorited, current.Slot);
            FavoriteNeedsCheck = false;
            string message = current.Favorited
                ? current.Slot >= 0
                    ? "已收藏到 " + _services.Settings.Account.FavoriteSlotName(current.Slot)
                    : "已收藏（分类待核实）"
                : "未收藏";
            StatusText = message;
            _host.Notify(message);
            FavoriteChanged?.Invoke(this, EventArgs.Empty);
            return new FavoriteUpdateResult(FavoriteUpdateOutcome.Succeeded, message, current.Favorited, current.Slot, true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return FavoriteUpdateResult.Unknown("已取消");
        }
        catch (Exception ex) when (ex is EhException or HttpRequestException)
        {
            StatusText = "无法读取收藏状态：" + ex.Message;
            return FavoriteUpdateResult.Unknown(StatusText);
        }
        finally
        {
            FavoriteBusy = false;
        }
    }

    [RelayCommand]
    private async Task CheckFavoriteAsync() => await CheckFavoriteStateAsync();

    /// <summary>Rebuilds the slot list so settings renames appear immediately.</summary>
    public void RebuildFavoriteSlots()
    {
        int selected = _favoriteSlot;

        FavoriteSlots.Clear();
        FavoriteSlots.Add(new FeedOption("-1", "未收藏"));
        if (selected == -2) FavoriteSlots.Add(new FeedOption("-2", "已收藏（分类未知）"));
        for (int index = 0; index < 10; index++)
        {
            FavoriteSlots.Add(new FeedOption(index.ToString(), _services.Settings.Account.FavoriteSlotName(index)));
        }

        FeedOption? option = selected >= 0
            ? FavoriteSlots.FirstOrDefault(o => o.Key == selected.ToString())
            : selected == -2
                ? FavoriteSlots.FirstOrDefault(o => o.Key == "-2")
                : FavoriteSlots[0];

        SelectedSlot = option;
        if (option is not null) option.IsActive = true;
    }

    [RelayCommand]
    private async Task RefreshAsync() => await InitializeAsync();

    [RelayCommand]
    private void Read()
    {
        if (_details is null) return;

        // Already on disk: read the local copy, not the online one.
        if (IsInLocalLibrary && _host.OpenLocal(_summary.Gid))
        {
            _host.Notify("已打开本地副本");
            return;
        }

        ReadOnline();
    }

    [RelayCommand]
    private void ReadPartialLocal() => _host.OpenLocal(_summary.Gid, allowIncomplete: true);

    [RelayCommand]
    private void ReadOnline()
    {
        StartOnlineReading(null);
    }

    private void StartOnlineReading(int? page)
    {
        if (_disposed || _details is null) return;
        var quality = IsOriginalQuality ? ImageQuality.Original : ImageQuality.Resampled;
        ReadRequested?.Invoke(this, new OnlineReadRequest(_details, quality, page, _previewPage));
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (_details is null) return;
        await _host.DownloadDetailsAsync(_details, IsOriginalQuality
            ? ImageQuality.Original
            : ImageQuality.Resampled);
    }

    [RelayCommand]
    private void OpenTorrents()
    {
        if (_details is null) return;
        TorrentsRequested?.Invoke(this, _details);
    }

    [RelayCommand]
    private void OpenArchive()
    {
        if (_details is null) return;
        if (!IsSignedIn)
        {
            _host.Notify("归档下载需要登录 E-Hentai 账号");
            return;
        }

        ArchiveRequested?.Invoke(this, _details);
    }

    internal void NotifyCommentCopyResult(bool copied)
    {
        if (!_disposed) _host.Notify(copied ? "评论和链接已复制" : "无法复制评论，请重试");
    }

    internal void NotifyLinkCopyResult(bool copied)
    {
        if (!_disposed) _host.Notify(copied ? "画廊链接已复制" : "无法复制画廊链接，请重试");
    }

    [RelayCommand]
    private void OpenInBrowser()
    {
        _host.OpenExternal(Url);
    }

    [RelayCommand]
    private void OpenHathPage() => _host.OpenExternal(EhUrls.HathClient(_summary.Site ?? _host.Site));

    [RelayCommand]
    private void SearchTag(TagChip? chip)
    {
        if (chip is null) return;
        TagSearchRequested?.Invoke(this, chip.Term);
    }

    [RelayCommand]
    private async Task RateAsync()
    {
        if (_disposed || !ShowGalleryRating || _details is not { } details || SelectedStars is not double stars || !StarOptions.Contains(stars)) return;
        if (!details.CanUseApi)
        {
            RatingStatus = "评分需要登录（匿名页面没有 API 身份）";
            return;
        }

        RatingStatus = "正在提交评分…";
        try
        {
            var (average, count, error) = await _services.Online.RateGalleryAsync(details, stars, _lifetime.Token);
            if (_disposed || details != _details) return;
            if (error != null)
            {
                RatingStatus = "评分失败：" + error;
                return;
            }

            details.Rating = average;
            details.RatingCount = count;
            _myRating = stars;
            OnPropertyChanged(nameof(MyRating));
            OnPropertyChanged(nameof(MyRatingText));
            RatingStatus = "评分已提交";
            BuildMetadata(details);
            RaiseMetadata();
        }
        catch (Exception ex) when (ex is EhException or HttpRequestException or OperationCanceledException)
        {
            if (!_disposed && details == _details) RatingStatus = "评分失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private async Task PostCommentAsync()
    {
        if (_details is null) return;
        if (!IsSignedIn)
        {
            CommentStatus = "需要登录后才能评论";
            return;
        }

        if (!CanPostComment || _disposed) return;
        string text = CommentText;
        if (string.IsNullOrWhiteSpace(text))
        {
            CommentStatus = "评论内容不能为空";
            return;
        }

        PostingComment = true;
        CommentStatus = _editingCommentId is null ? "正在发布…" : "正在保存修改…";
        try
        {
            EhCommentActionResult result = await _services.Online
                .PostCommentAsync(_details.Gid, _details.Token, text, _editingCommentId, _lifetime.Token, _details.Site)
                .ConfigureAwait(true);

            if (_disposed) return;
            if (result.Success)
            {
                if (IsEditingComment) EndEdit();
                else if (CommentText == text) CommentText = string.Empty;
                CommentStatus = result.Message;
                await LoadCommentsAsync();
            }
            else CommentStatus = result.Message;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is EhException or HttpRequestException or OperationCanceledException)
        {
            CommentStatus = "无法确认提交结果，请先刷新核实：" + ex.Message;
        }
        finally
        {
            PostingComment = false;
        }
    }

    [RelayCommand]
    private Task ReloadCommentsAsync() => CanRefreshComments ? LoadCommentsAsync() : Task.CompletedTask;

    private async Task LoadCommentsAsync()
    {
        if (_disposed || !ShowGalleryComments || _details is not { } details) return;

        LoadingComments = true;
        try
        {
            EhCommentList list = await _services.Online
                .GetCommentsAsync(_details.Gid, _details.Token, _lifetime.Token, _details.Site)
                .ConfigureAwait(true);
            if (_disposed || _details != details) return;
            details.CanPostComment = list.CanPost;
            details.HasMoreComments = list.HasMore;
            details.Comments.Clear();
            details.Comments.AddRange(list.Comments);
            RebuildComments(details.Comments);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is EhException or HttpRequestException or OperationCanceledException)
        {
            CommentStatus = "评论加载失败：" + ex.Message;
        }
        finally
        {
            LoadingComments = false;
        }
    }

    public async Task StartEditCommentAsync(CommentItemViewModel item)
    {
        if (_disposed || _details is not { } details || !item.CanEdit || !CanRefreshComments || !Comments.Contains(item)) return;
        if (IsEditingComment)
        {
            CommentStatus = "请先保存或取消当前编辑";
            return;
        }

        _fetchingOriginal = true;
        NotifyCommentState();
        CommentStatus = "正在获取评论原文…";
        try
        {
            string original = await _services.Online.GetEditableCommentAsync(details, item.Id, _lifetime.Token);
            if (_disposed || _details != details || !Comments.Contains(item)) return;
            _draft = CommentText;
            _editingCommentId = item.Id;
            CommentText = original;
            CommentStatus = "正在编辑评论，保存后立即生效";
            OnPropertyChanged(nameof(IsEditingComment));
            OnPropertyChanged(nameof(CommentSubmitText));
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) when (ex is EhException or HttpRequestException or OperationCanceledException)
        {
            CommentStatus = "获取原文失败，已保留草稿：" + ex.Message;
        }
        finally
        {
            _fetchingOriginal = false;
            NotifyCommentState();
        }
    }

    private void EndEdit()
    {
        _editingCommentId = null;
        CommentText = _draft;
        _draft = string.Empty;
        OnPropertyChanged(nameof(IsEditingComment));
        OnPropertyChanged(nameof(CommentSubmitText));
        NotifyCommentState();
    }

    [RelayCommand]
    private void CancelEdit()
    {
        if (!IsEditingComment || !CommentBoxEnabled) return;
        EndEdit();
        CommentStatus = string.Empty;
    }

    public async Task VoteCommentAsync(CommentItemViewModel item, int vote)
    {
        if (_disposed || _details is null || !CanRefreshComments || !Comments.Contains(item) ||
            !(vote == 1 ? item.CanVoteUp : vote == -1 && item.CanVoteDown)) return;
        _voting = true;
        NotifyCommentState();
        try
        {
            // 站点通过再次提交同一方向撤票，以返回的 comment_vote 为准。
            EhCommentActionResult result = await _services.Online.VoteCommentAsync(_details, item.Id, vote, _lifetime.Token);
            if (_disposed || !Comments.Contains(item)) return;
            CommentStatus = result.Message;
            if (result.Success) item.ApplyVote(result);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) when (ex is EhException or HttpRequestException or OperationCanceledException)
        {
            CommentStatus = "投票失败：" + ex.Message;
        }
        finally
        {
            _voting = false;
            NotifyCommentState();
        }
    }

    private void RaiseMetadata()
    {
        foreach (string property in new[]
                 {
                     nameof(JapaneseTitle), nameof(HasJapaneseTitle), nameof(CategoryText), nameof(CategoryBrush),
                     nameof(PagesText), nameof(RatingText), nameof(RatingCountText), nameof(PostedText),
                     nameof(UploaderText), nameof(FileSizeText), nameof(LanguageText), nameof(VisibleText),
                     nameof(ParentText), nameof(MetaLine), nameof(Title), nameof(TorrentText), nameof(HasTorrents),
                     nameof(HasArchive), nameof(FavoriteCountText), nameof(CanInteract), nameof(CanPostComment),
                     nameof(CanChangeFavorite), nameof(CanOpenFavoriteDialog),
                 })
        {
            OnPropertyChanged(property);
        }
    }
    public void Dispose()
    {
        _disposed = true;
        CancelPreviewLoad();
        _host.LocalStateChanged -= OnWorkStateChanged;
        _services.GalleryPreferencesChanged -= OnGalleryPreferencesChanged;
        _services.Downloads.Changed -= OnWorkStateChanged;
        _lifetime.Cancel();
    }
}
