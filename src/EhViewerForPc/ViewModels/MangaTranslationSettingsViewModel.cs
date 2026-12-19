using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Storage;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed partial class MangaTranslationSettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly MangaTranslationBackendService _backend;
    private readonly Func<string, IProgress<MangaTranslationInstallProgress>, CancellationToken, MangaTranslationModelOption, Task> _installResources;
    private MangaTranslationModelOption? _selectedModel;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _installation;
    private Task? _cancelCallbacks;
    private bool _disposed;
    private int _checkRevision;
    private bool _nativeLibrariesAvailable = true;
    private string _modelDirectory;
    private string _savedDirectory;
    private bool _isBusy;
    private bool _isReady;
    private bool _isInstalling;
    private bool _isCancelling;
    private bool _offerRetry;
    private string _operationStatus = "正在检查本地资源…";
    private string _bubbleModelStatus = "正在检查泡外音效过滤的气泡模型…";
    private string _directoryError = "";
    private double _progress = -1;

    internal MangaTranslationSettingsViewModel(AppServices services)
        : this(services, services.MangaTranslationBackend.InstallAsync, initialModel: null)
    {
    }

    internal MangaTranslationSettingsViewModel(AppServices services,
        Func<string, IProgress<MangaTranslationInstallProgress>, CancellationToken, Task> installResources,
        MangaTranslationModelOption initialModel)
        : this(services, (directory, progress, token, _) => installResources(directory, progress, token), initialModel)
    {
    }

    private MangaTranslationSettingsViewModel(AppServices services,
        Func<string, IProgress<MangaTranslationInstallProgress>, CancellationToken, MangaTranslationModelOption, Task> installResources,
        MangaTranslationModelOption? initialModel)
    {
        _services = services;
        _backend = services.MangaTranslationBackend;
        _installResources = installResources;
        MangaTranslationPreferences preferences = services.GetMangaTranslationPreferences();
        _selectedModel = initialModel ?? preferences.Model;
        if (_selectedModel is null) _operationStatus = "请先选择一个本地翻译候选模型。";
        string configured = preferences.ModelDirectory ?? "";
        _savedDirectory = _modelDirectory = configured.Length == 0 ? _backend.DefaultModelDirectory : configured;
    }

    public IReadOnlyList<MangaTranslationModelOption> Models => MangaTranslationModelOption.Choices;

    public string RecognitionDescription => MangaOcrModel.Current == MangaOcrModel.Manga
        ? "两个翻译模型共用 PaddleOCR-VL 1.8 漫画微调 Q8（约 1.38 GB）。已校验的翻译权重可以继续使用。"
        : "两个翻译模型共用 PaddleOCR-VL 1.8 识别资源（约 1.82 GB）。已下载并通过校验的翻译权重可以继续使用。";

    public MangaTranslationModelOption? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (!CanSelectModel || value is null || MangaTranslationModelOption.Find(value.Id) != value || !SetProperty(ref _selectedModel, value)) return;
            OnPropertyChanged(nameof(CanInstall));
            OnPropertyChanged(nameof(RequiresNonCommercialLicense));
            OnPropertyChanged(nameof(InstallLabel));
            _services.SaveTranslationModel(value);
            IsReady = false;
            OperationStatus = "正在检查所选模型…";
            _ = CheckResourcesAsync();
        }
    }

    public string ModelDirectory
    {
        get => _modelDirectory;
        set
        {
            if (!SetProperty(ref _modelDirectory, value ?? "")) return;
            DirectoryError = "";
            UpdateActions();
        }
    }

    public string DirectoryError
    {
        get => _directoryError;
        private set
        {
            if (SetProperty(ref _directoryError, value)) OnPropertyChanged(nameof(HasDirectoryError));
        }
    }

    public bool HasDirectoryError => DirectoryError.Length != 0;
    public bool HasUnsavedDirectory => !PathIdentity.Comparer.Equals(ModelDirectory.Trim(), _savedDirectory);
    public bool CanEditDirectory => !_disposed && !IsInstalling;
    public bool CanSelectModel => CanEditDirectory && Models.Count > 0;
    public bool CanInstall => SelectedModel is not null && CanEditDirectory && !IsBusy && _nativeLibrariesAvailable && !HasUnsavedDirectory && !HasDirectoryError;
    public bool CanCheckResources => CanEditDirectory && !IsBusy && !HasUnsavedDirectory;
    public bool RequiresNonCommercialLicense => SelectedModel?.IsJmanga == true;
    public bool CanCancel => IsInstalling && !_isCancelling;
    public string InstallLabel => RequiresNonCommercialLicense && !IsReady
        ? "同意许可并准备模型"
        : _offerRetry ? "重试准备模型" : IsReady ? "校验并补齐资源" : "下载并准备模型";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value)) UpdateActions();
        }
    }

    public bool IsReady
    {
        get => _isReady;
        private set
        {
            if (SetProperty(ref _isReady, value)) OnPropertyChanged(nameof(InstallLabel));
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (!SetProperty(ref _isInstalling, value)) return;
            OnPropertyChanged(nameof(CanCancel));
            UpdateActions();
        }
    }

    public string OperationStatus
    {
        get => _operationStatus;
        private set => SetProperty(ref _operationStatus, value);
    }

    public string BubbleModelStatus
    {
        get => _bubbleModelStatus;
        private set => SetProperty(ref _bubbleModelStatus, value);
    }

    public double Progress
    {
        get => _progress;
        private set
        {
            if (SetProperty(ref _progress, value)) OnPropertyChanged(nameof(IsProgressIndeterminate));
        }
    }

    public bool IsProgressIndeterminate => Progress < 0;

    [RelayCommand]
    internal Task CheckResourcesAsync() => CanEditDirectory && !HasUnsavedDirectory
        ? CheckDirectoryAsync(_services.Settings.MangaTranslationModelDirectory)
        : Task.CompletedTask;

    [RelayCommand]
    private Task RestoreDefaultDirectoryAsync() => ApplyDirectoryAsync("");

    internal Task PickDirectoryAsync(string path) => ApplyDirectoryAsync(path);

    internal void CommitDirectory()
    {
        if (HasUnsavedDirectory) _ = ApplyDirectoryAsync(ModelDirectory.Trim());
    }

    // 在退出前只校验本机路径与目录边界，不必等待模型与气泡资源的检查。
    private Task ApplyDirectoryAsync(string configured, bool checkResources = true)
    {
        if (!CanEditDirectory) return Task.CompletedTask;
        ModelDirectory = configured;
        try
        {
            string directory = _backend.GetModelDirectory(configured);
            EnsureOutsideLibrary(directory, SnapshotProtectedRoots());
            _services.SaveMangaTranslationModelDirectory(configured.Length == 0 ? "" : directory);
            _savedDirectory = directory;
            ModelDirectory = directory;
            DirectoryError = "";
            UpdateActions();
            if (checkResources) return CheckResourcesAsync();
        }
        catch (MangaTranslationException ex) { DirectoryError = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            DirectoryError = "无法使用该模型目录，请检查路径和访问权限。";
        }
        return Task.CompletedTask;
    }

    internal void ReportDirectoryPickerFailure()
    {
        if (_disposed) return;
        DirectoryError = "无法打开目录选择器，请直接输入本机目录路径。";
        UpdateActions();
    }

    private async Task CheckDirectoryAsync(string configured)
    {
        int revision = ++_checkRevision;
        IsBusy = true;
        DirectoryError = "";
        var model = SelectedModel;
        string[] protectedRoots = SnapshotProtectedRoots();
        try
        {
            var result = await Task.Run(() =>
            {
                string directory = _backend.GetModelDirectory(configured);
                EnsureOutsideLibrary(directory, protectedRoots);
                bool native = MangaTranslationBackendService.HasNativeLibraries();
                var recognition = native ? _backend.Resolve(configured, model)?.Recognition : null;
                return (Native: native, Ready: recognition == MangaOcrModel.Current,
                    UsingOfficial: recognition == MangaOcrModel.Official && MangaOcrModel.Current == MangaOcrModel.Manga,
                    Bubble: MangaTranslationAssetInstaller.GetBubbleModelStatus(directory));
            }, _lifetime.Token);
            if (_disposed || revision != _checkRevision) return;

            _nativeLibrariesAvailable = result.Native;
            IsReady = result.Ready;
            SetBubbleModelStatus(result.Bubble);
            SetRetryLabel(false);
            OperationStatus = model is null ? "请先选择一个本地翻译候选模型。" :
                result.UsingOfficial ? "当前使用已校验的官方版。可以在此准备漫画 Q8，已有完整文件时首次翻译会在本机校验后切换。" :
                result.Ready ? "本地资源已就绪，可以在阅读器翻译本页。" : result.Native
                ? $"请准备 {MangaOcrModel.Current.Name} 与所选翻译模型。已通过校验的文件会复用。"
                : MangaTranslationBackendService.MissingNativeLibrariesMessage;
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (MangaTranslationException ex)
        {
            if (!_disposed && revision == _checkRevision && !HasUnsavedDirectory) DirectoryError = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!_disposed && revision == _checkRevision && !HasUnsavedDirectory) DirectoryError = "无法使用该模型目录，请检查路径和访问权限。";
        }
        finally
        {
            if (!_disposed && revision == _checkRevision) IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (!CanInstall || SelectedModel is not { } model) return;
        string configured = _services.Settings.MangaTranslationModelDirectory;
        string[] protectedRoots = SnapshotProtectedRoots();
        using var job = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _installation = job;
        IsBusy = true;
        IsInstalling = true;
        SetRetryLabel(false);
        Progress = -1;
        OperationStatus = "正在检查本地模型…";
        var progress = new Progress<MangaTranslationInstallProgress>(update =>
        {
            if (_disposed || _installation != job || job.IsCancellationRequested) return;
            Progress = double.IsFinite(update.Fraction) && update.Fraction >= 0 ? Math.Min(update.Fraction, 1) : -1;
            OperationStatus = update.Message;
        });
        try
        {
            await Task.Run(async () =>
            {
                EnsureOutsideLibrary(_backend.GetModelDirectory(configured), protectedRoots);
                await _installResources(configured, progress, job.Token, model).ConfigureAwait(false);
            }, job.Token);
            if (_disposed) return;

            var result = await Task.Run(() => (Ready: _backend.IsReady(configured, model),
                Bubble: MangaTranslationAssetInstaller.GetBubbleModelStatus(_backend.GetModelDirectory(configured))), job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (!_disposed)
            {
                IsReady = result.Ready;
                SetBubbleModelStatus(result.Bubble);
                if (result.Ready) _services.NotifyTranslationResourcesReady();
                SetRetryLabel(!result.Ready);
                OperationStatus = result.Ready
                    ? "本地资源已就绪，可以在阅读器翻译本页。"
                    : "资源仍未准备完整，请重新尝试。";
            }
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (!_disposed)
            {
                SetRetryLabel(true);
                OperationStatus = "已取消准备。已校验完整的模型会保留，可点击重试。";
            }
        }
        catch (MangaTranslationException ex)
        {
            if (!_disposed)
            {
                SetRetryLabel(true);
                OperationStatus = ex.Message;
            }
        }
        catch (Exception ex)
        {
            _services.Log.Warn("漫画翻译资源准备失败：" + ex.GetType().Name);
            if (!_disposed)
            {
                SetRetryLabel(true);
                OperationStatus = "无法准备本地模型，请检查网络、磁盘空间和目录权限后重试。";
            }
        }
        finally
        {
            _installation = null;
            if (_cancelCallbacks is { } cancelCallbacks)
            {
                _cancelCallbacks = null;
                try { await cancelCallbacks; }
                catch (AggregateException ex) { _services.Log.Warn("取消漫画翻译资源准备失败：" + ex.GetType().Name); }
            }
            _isCancelling = false;
            if (!_disposed)
            {
                IsInstalling = false;
                IsBusy = false;
            }
        }
    }

    private void SetBubbleModelStatus(MangaBubbleModelStatus status) => BubbleModelStatus = status switch
    {
        MangaBubbleModelStatus.Ready => "泡外拟声词过滤资源已就绪。",
        MangaBubbleModelStatus.Invalid => "气泡模型未启用。模型目录中的 bubblepop.onnx 未通过校验，原文件已保留。",
        _ => "气泡模型未启用。准备或补齐模型时会尝试下载 BubblePop（约 3.75 MB）。",
    };

    [RelayCommand]
    private void CancelInstall()
    {
        if (!CanCancel || _installation is null) return;
        _isCancelling = true;
        OnPropertyChanged(nameof(CanCancel));
        Progress = -1;
        OperationStatus = "正在取消，等待当前下载或校验收尾…";
        // 下载、磁盘和进程注册的取消回调可能需要排队，不占用界面线程。
        _cancelCallbacks = _installation.CancelAsync();
    }

    private void SetRetryLabel(bool value)
    {
        if (_offerRetry == value) return;
        _offerRetry = value;
        OnPropertyChanged(nameof(InstallLabel));
    }

    private string[] SnapshotProtectedRoots() => _services.Settings.Sources.Select(source => source.RootPath)
        .Append(_services.Downloads.RootPath)
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .ToArray();

    internal static void EnsureOutsideLibrary(string directory, IEnumerable<string> protectedRoots)
    {
        string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        foreach (string protectedRoot in protectedRoots)
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(protectedRoot));
            if (PathIdentity.Comparer.Equals(root, candidate) || PathIdentity.IsDescendantOf(candidate, root) ||
                PathIdentity.IsDescendantOf(root, candidate))
            {
                throw new MangaTranslationException("模型目录需要与图库和下载目录分开，请选择专用的本机目录。");
            }
        }
    }

    private void UpdateActions()
    {
        OnPropertyChanged(nameof(HasUnsavedDirectory));
        OnPropertyChanged(nameof(CanEditDirectory));
        OnPropertyChanged(nameof(CanSelectModel));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanCheckResources));
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (HasUnsavedDirectory) _ = ApplyDirectoryAsync(ModelDirectory.Trim(), checkResources: false);
        _disposed = true;
        _ = CancelLifetimeAsync();
    }

    private async Task CancelLifetimeAsync()
    {
        try { await _lifetime.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException ex) { _services.Log.Warn("结束漫画翻译资源准备失败：" + ex.GetType().Name); }
        finally { _lifetime.Dispose(); }
    }
}
