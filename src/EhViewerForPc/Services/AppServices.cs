using EhViewerForPc.Core.Download;
using System.Text.Json;
using EhViewerForPc.Core.Imaging;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Scanning;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Services;

/// <summary>
/// Application-wide service container. Created once on the UI thread before the
/// main window is shown and disposed when the application exits.
/// </summary>
public sealed partial class AppServices : IDisposable
{
    private bool _disposed;
    private readonly object _settingsSaveGate = new();
    private long _settingsRevision;
    private (int Megabytes, int Days)? _cachePolicy;

    private AppServices(AppPaths paths, AppSettings settings, Func<AppSettings, EhClient>? createOnline = null, Action<string>? recycleDirectory = null)
    {
        _recycleDirectory = recycleDirectory ?? WindowsRecycleBin.MoveDirectory;
        Paths = paths;
        Settings = settings;
        Log = new LogService(paths.LogDirectory);
        SettingsStore = new SettingsStore(paths);
        Writes = new DeferredSaveQueue();
        Progress = new ProgressStore(paths);
        Works = new WorkCatalog(paths, Writes);
        CacheStore = new LibraryCacheStore(paths);
        Scanner = new LibraryScanner();
        Decoder = new ImageDecoder(Log);
        MangaTranslationBackend = new MangaTranslationBackendService(Paths);
        MangaTranslation = new MangaTranslationService(Paths, Decoder, Log, MangaTranslationBackend,
            GetMangaTranslationPreferences);
        Images = new ImageLoader(Decoder, Log);
        Covers = new CoverService(Images, Log, Paths.CoverCacheDirectory);
        Dimensions = new PageDimensionService(paths, Decoder, Log);
        Online = createOnline?.Invoke(settings) ?? new EhClient(settings, message => Log.Warn(message), paths);
        PageImages = new GalleryImageStore(paths, Online);
        OnlineImages = new OnlineImageService(paths, Online, Images, Log, settings, PageImages);
        TagTranslation = new TagTranslationService(paths, settings, Online, Log);
        Downloads = new DownloadManager(paths, settings, Online, message => Log.Warn(message), PageImages);
        Downloads.GalleryDetailsFetched += (_, details) => Works.Upsert(WorkRecord.FromDetails(details));
        ImageSearch = new LocalImageSearchService(this);
        PageImages.FindLocalPage = Downloads.FindPage;
        ApplySettings(settings);
    }

    public static AppServices Current { get; private set; } = null!;

    public AppPaths Paths { get; }
    public AppSettings Settings { get; private set; }
    public LogService Log { get; }
    public SettingsStore SettingsStore { get; }
    public ProgressStore Progress { get; }
    public DeferredSaveQueue Writes { get; }
    public WorkCatalog Works { get; }
    public LibraryCacheStore CacheStore { get; }
    public LibraryScanner Scanner { get; }
    public ImageDecoder Decoder { get; }
    internal MangaTranslationService MangaTranslation { get; }
    internal MangaTranslationBackendService MangaTranslationBackend { get; }
    public ImageLoader Images { get; }
    public CoverService Covers { get; }
    public PageDimensionService Dimensions { get; }

    /// <summary>E-Hentai / ExHentai client (browsing, search, account).</summary>
    public EhClient Online { get; }

    /// <summary>Thumbnail and page cache for online content.</summary>
    public OnlineImageService OnlineImages { get; }
    public GalleryImageStore PageImages { get; }

    /// <summary>EhTagTranslation database (lazy, updatable from settings).</summary>
    public TagTranslationService TagTranslation { get; }

    /// <summary>Independent download engine.</summary>
    public DownloadManager Downloads { get; }

    /// <summary>Gets the lazy managed local image retrieval service.</summary>
    public LocalImageSearchService ImageSearch { get; }

    public static AppServices Initialize(AppPaths? paths = null)
        => InitializeCore(paths ?? new AppPaths(), null);

    internal static AppServices Initialize(AppPaths paths, Func<AppSettings, EhClient> createOnline, Action<string>? recycleDirectory = null)
        => InitializeCore(paths, createOnline, recycleDirectory);

    private static AppServices InitializeCore(AppPaths paths, Func<AppSettings, EhClient>? createOnline, Action<string>? recycleDirectory = null)
    {
        paths.EnsureCreated();
        var store = new SettingsStore(paths);
        AppSettings settings = store.Load(out string? error);
        var services = new AppServices(paths, settings, createOnline, recycleDirectory);
        if (error is not null)
        {
            services.Log.Warn("Settings load failed: " + error);
        }

        Current = services;
        return services;
    }

    public void ApplySettings(AppSettings settings)
    {
        Settings = settings;
        ImageSearch?.ApplySettings();
        ImageMemoryBudget.Configure(settings.PageCacheMegabytes);
        Images.MaxMegapixels = settings.MaxDecodeMegapixels;
        Images.MaxDimension = settings.MaxDecodeDimension;
        Images.CoverDecodeWidth = settings.CoverDecodeWidth;

        // A smaller disk budget must take effect immediately, not after the next
        // batch of writes.
        var policy = (settings.OnlineCacheMegabytes, settings.OnlineCacheDays);
        if (_cachePolicy != policy)
        {
            _cachePolicy = policy;
            OnlineImages.ApplyPolicy();
        }
    }

    public bool TrySaveSettings(out string? error)
    {
        ApplySettings(Settings);
        // Capture on the caller/UI thread; serialize shared mutable settings only here.
        AppSettings snapshot = JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(Settings, StorageJsonContext.Default.AppSettings), StorageJsonContext.Default.AppSettings)!;
        long revision = Interlocked.Increment(ref _settingsRevision);
        Writes.Schedule("settings", () => { lock (_settingsSaveGate) { if (revision != _settingsRevision) return; if (!SettingsStore.Save(snapshot, out var failure)) Log.Warn("Settings save failed: " + failure); } });
        error = null;
        return true;
    }

    internal event EventHandler? TranslationPreferencesChanged;
    internal event EventHandler? GalleryPreferencesChanged;

    internal void SaveGalleryPreferences()
    {
        TrySaveSettings(out _);
        GalleryPreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool SetCommentUserBlocked(string name, bool blocked)
    {
        name = name.Trim();
        if (name.Length == 0) return false;
        var users = Settings.Online.BlockedCommentUsers;
        if (!(blocked ? users.Add(name) : users.Remove(name))) return false;
        SaveGalleryPreferences();
        return true;
    }
    internal event EventHandler? ReaderAutoTranslationChanged;

    internal void SaveReaderAutoTranslation(bool enabled)
    {
        if (Settings.AutoTranslateReaderPages == enabled) return;
        Settings.AutoTranslateReaderPages = enabled;
        TrySaveSettings(out _);
        ReaderAutoTranslationChanged?.Invoke(this, EventArgs.Empty);
        if (!enabled) MangaTranslation.RequestWorkerRelease();
    }

    internal void NotifyTranslationResourcesReady() =>
        TranslationPreferencesChanged?.Invoke(this, EventArgs.Empty);

    internal MangaTranslationPreferences GetMangaTranslationPreferences() => new(
        Settings.MangaTranslationModelDirectory, MangaTranslationModelOption.Find(Settings.MangaTranslationModelId));

    internal void SaveTranslationModel(MangaTranslationModelOption model)
    {
        if (GetMangaTranslationPreferences().Model == model) return;
        Settings.MangaTranslationModelId = model.Id;
        TrySaveSettings(out _);
        MangaTranslation.RequestWorkerRelease();
        TranslationPreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void SaveMangaTranslationModelDirectory(string directory)
    {
        if (PathIdentity.Comparer.Equals(Settings.MangaTranslationModelDirectory, directory)) return;
        Settings.MangaTranslationModelDirectory = directory;
        TrySaveSettings(out _);
        MangaTranslation.RequestWorkerRelease();
        TranslationPreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<bool> RelocateDownloadsAsync(string target, IProgress<DownloadMoveProgress>? progress, CancellationToken token) =>
        Task.Run(() => Downloads.RelocateRootAsync(target, progress, token, () =>
        {
            lock (_settingsSaveGate)
            {
                Interlocked.Increment(ref _settingsRevision);
                if (!SettingsStore.Save(Settings, out var error)) throw new IOException(error);
            }
        }), token);

    public Task ChangeDownloadRootWithoutMovingAsync(string target, bool registerAsSource) => Task.Run(() =>
        Downloads.ChangeRootWithoutMoving(target, registerAsSource, () =>
        {
            lock (_settingsSaveGate)
            {
                Interlocked.Increment(ref _settingsRevision);
                if (!SettingsStore.Save(Settings, out var error)) throw new IOException(error);
            }
        }));

    /// <summary>Rebuilds the HTTP stacks after proxy/DNS/hosts changes.</summary>
    public void ReloadNetwork()
    {
        Online.ReloadNetwork();
    }

    /// <summary>
    /// Registers the download root as a library source so finished downloads
    /// appear in the local library without any extra setup.
    /// </summary>
    public LibrarySource? EnsureDownloadSource()
    {
        if (!Settings.Download.AddAsSource) return null;

        string root = Downloads.RootPath;
        return TryCreateDownloadDirectory(root) ? RegisterDownloadSource(root) : null;
    }

    public async Task<LibrarySource?> EnsureDownloadSourceAsync(CancellationToken token)
    {
        if (!Settings.Download.AddAsSource) return null;

        string root = Downloads.RootPath;
        bool created = await Task.Run(() => TryCreateDownloadDirectory(root), token);
        token.ThrowIfCancellationRequested();
        if (!created || !Settings.Download.AddAsSource || !PathIdentity.Comparer.Equals(root, Downloads.RootPath)) return null;
        return RegisterDownloadSource(root);
    }

    private bool TryCreateDownloadDirectory(string root)
    {
        try
        {
            Directory.CreateDirectory(root);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Create download root failed: " + root + " | " + ex.Message);
            return false;
        }
    }

    internal string? CheckSourceRegistration(string root)
    {
        if (!Settings.ImageSearch.Enabled) return null;
        return CheckIndexDirectory(Settings.ImageSearch.StorageDirectory,
            Settings.Sources.Append(new LibrarySource { RootPath = AppSettings.NormalizeRoot(root) }));
    }

    internal string? CheckIndexDirectory(string configured, IEnumerable<LibrarySource> sources)
    {
        try
        {
            string path = configured.Length == 0 ? Path.Combine(Paths.BaseDirectory, "image-search") : configured;
            if (!PathIdentity.HasValidDirectorySyntax(path) || File.Exists(path)) throw new ArgumentException();
            LocalImageSearchService.ValidateStorage(path, sources);
            return null;
        }
        catch (InvalidOperationException ex) { return ex.Message; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return "请填写完整、可用的图片索引目录，或留空使用默认位置。";
        }
    }

    private LibrarySource? RegisterDownloadSource(string root)
    {
        // 启动时也会注册，创建目录期间用户还可能切换索引位置。
        if (CheckSourceRegistration(root) is { } error)
        {
            Log.Warn("未注册下载目录：" + error);
            Settings.Download.AddAsSource = false;
            TrySaveSettings(out _);
            return null;
        }
        LibrarySource source = Settings.AddSource(root, "下载目录");
        TrySaveSettings(out _);
        return source;
    }

    public bool TrySaveProgress(out string? error)
    {
        Writes.Schedule("progress", () => { if (!Progress.Save(out var failure)) Log.Warn("Progress save failed: " + failure); });
        error = null;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            Progress.Save(out _);
        }
        catch
        {
            // Best effort on shutdown.
        }

        Downloads.Dispose();
        ImageSearch.Dispose();
        MangaTranslation.Dispose();
        MangaTranslationBackend.Dispose();
        Writes.Dispose();
        Online.Dispose();
        Covers.Dispose();
        Decoder.Dispose();
    }
}
