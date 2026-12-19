using System.Text;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Controls;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed partial class ReaderViewModel
{
    private readonly Func<ReaderTranslationImage, MangaTranslationPageContext, CancellationToken, bool, Task<MangaTranslationResponse>> _translatePage;
    private readonly Func<bool> _hasTranslationModel;
    private readonly Guid _translationReader = Guid.NewGuid();
    private CancellationTokenSource? _translationJob;
    private ReaderTranslationImage? _attemptedTranslationImage;
    private bool _automaticTranslationJob;
    private bool _usedAutomaticFilter;
    private int? _lastSkippedPage;
    private bool _hasSkippedTranslation;
    private bool _allTranslationsSkipped;
    private bool _automaticTranslationStatus;
    private bool _isTranslationOpen;
    private bool _isTranslationRunning;
    private bool _showTranslationSettings;
    private bool _showTranslatedImage;
    private MangaTranslationOverlay? _translationOverlay;
    private string _translationStatus = "";
    private string _translationText = "";
    private string _translationExecutionDetails = "";
    private bool _hasTranslationGpuFallback;
    private bool _translationExecutionFromCache;
    private string _translationScene = "";
    private bool _usedTranslationScene;

    internal event EventHandler? AutoTranslationRequested;

    public bool AutoTranslateReaderPages
    {
        get => _services.Settings.AutoTranslateReaderPages;
        set => _services.SaveReaderAutoTranslation(value);
    }

    private bool SkipChineseBook => AutoTranslateReaderPages && _source.LanguageHint == ReaderLanguage.Chinese;

    internal bool CanScheduleAutoTranslation => !_disposed && AutoTranslateReaderPages && !SkipChineseBook && _hasTranslationModel();

    public string AutomaticTranslationStatus => SkipChineseBook ? "中文作品，已跳过自动翻译。" :
        !_automaticTranslationStatus ? "" :
        _allTranslationsSkipped ? "已跳过，可手动翻译。" :
        HasTranslationGpuFallback ? (_translationExecutionFromCache ? "复用曾切换到 CPU 的翻译，可查看执行详情。" :
            "有模型切换到 CPU，可查看执行详情。") :
        HasTranslationText ? "" : TranslationStatus;
    public bool ShowAutomaticTranslationSettings => _automaticTranslationStatus && ShowTranslationSettings;

    public bool CanTranslateCurrentPage => !_disposed && HasPages && !IsCurrentPageMissing && !IsTranslationRunning &&
        (!_isRetrying || _retryPageNumber != CurrentPageNumber);

    public bool IsTranslationOpen
    {
        get => _isTranslationOpen;
        private set => SetProperty(ref _isTranslationOpen, value);
    }

    public bool IsTranslationRunning
    {
        get => _isTranslationRunning;
        private set
        {
            if (!SetProperty(ref _isTranslationRunning, value)) return;
            OnPropertyChanged(nameof(CanTranslateCurrentPage));
            OnPropertyChanged(nameof(CanRetryWithTranslationScene));
        }
    }

    public string TranslationStatus
    {
        get => _translationStatus;
        private set
        {
            if (SetProperty(ref _translationStatus, value)) OnPropertyChanged(nameof(AutomaticTranslationStatus));
        }
    }

    public string TranslationText
    {
        get => _translationText;
        private set
        {
            if (!SetProperty(ref _translationText, value)) return;
            OnPropertyChanged(nameof(HasTranslationText));
            OnPropertyChanged(nameof(HasTranslationResult));
            OnPropertyChanged(nameof(AutomaticTranslationStatus));
        }
    }

    public bool SupportsTranslationScene =>
        _services.GetMangaTranslationPreferences().Model?.SupportsSceneContext == true;

    public int MaximumTranslationSceneLength => MangaTranslationPageContext.MaximumSceneLength;

    public string TranslationScene
    {
        get => _translationScene;
        set
        {
            value ??= "";
            if (value.Length > MaximumTranslationSceneLength || !SetProperty(ref _translationScene, value)) return;
            OnPropertyChanged(nameof(CanRetryWithTranslationScene));
        }
    }

    public bool CanRetryWithTranslationScene => SupportsTranslationScene && CanTranslateCurrentPage &&
        (_usedTranslationScene || !string.IsNullOrWhiteSpace(TranslationScene));

    public bool HasTranslationText => TranslationText.Length > 0;
    public bool HasTranslationResult => HasTranslationText || HasTranslationExecution;
    public bool HasTranslationExecution => TranslationExecutionDetails.Length > 0;
    public string TranslationExecutionDetails => _translationExecutionDetails;
    public bool HasTranslationGpuFallback => _hasTranslationGpuFallback;
    public bool HasImageTranslation => _translationOverlay is not null;
    public string TranslationImageButtonText => _showTranslatedImage ? "显示原图" : "显示译文";
    public MangaTranslationOverlay? ActiveTranslationOverlay => _showTranslatedImage ? _translationOverlay : null;

    public bool ShowTranslationSettings
    {
        get => _showTranslationSettings;
        private set
        {
            if (SetProperty(ref _showTranslationSettings, value)) OnPropertyChanged(nameof(ShowAutomaticTranslationSettings));
        }
    }

    private Task<MangaTranslationResponse> TranslateWithReaderContextAsync(ReaderTranslationImage image,
        MangaTranslationPageContext context, CancellationToken token, bool retryGpu) =>
        _services.MangaTranslation.TranslateAsync(image, token, context, retryGpu);

    internal Task TranslateCurrentPageAsync(ReaderTranslationImage? image)
    {
        if (image is { } current && _attemptedTranslationImage == current && HasTranslationResult && !_hasSkippedTranslation)
        {
            OpenTranslationText();
            return Task.CompletedTask;
        }

        return TranslatePageAsync(image, currentImage: null);
    }

    internal Task RetryTranslationWithSceneAsync(ReaderTranslationImage? image)
    {
        if (image is null || !CanRetryWithTranslationScene) return Task.CompletedTask;
        string scene = TranslationScene.Trim();
        if (scene.Any(char.IsControl)) return Task.CompletedTask;
        return TranslatePageAsync(image, currentImage: null, scene.Length == 0 ? null : scene);
    }

    internal Task RetryTranslationGpuAsync(Func<ReaderTranslationImage?> currentImage)
    {
        ReaderTranslationImage? image = currentImage();
        if (!HasTranslationGpuFallback || image is null || _attemptedTranslationImage != image)
            return Task.CompletedTask;
        string? scene = _usedTranslationScene ? TranslationScene.Trim() : null;
        if (scene?.Any(char.IsControl) == true) return Task.CompletedTask;
        return TranslatePageAsync(image, currentImage, scene, retryGpu: true);
    }

    internal Task TranslatePageAutomaticallyAsync(ReaderTranslationImage image, Func<ReaderTranslationImage?> currentImage)
    {
        if (!CanScheduleAutoTranslation || image.IsAnimated || _attemptedTranslationImage == image)
            return Task.CompletedTask;
        if (_automaticTranslationJob) CancelAutomaticTranslation();
        return TranslatePageAsync(image, currentImage);
    }

    internal static bool HasNonJapaneseHint(string? language) =>
        !string.IsNullOrWhiteSpace(language) && !language.Equals("Japanese", StringComparison.OrdinalIgnoreCase) &&
        GalleryTags.KnownLanguages.Contains(language, StringComparer.OrdinalIgnoreCase);

    private async Task TranslatePageAsync(ReaderTranslationImage? image, Func<ReaderTranslationImage?>? currentImage, string? scene = null,
        bool retryGpu = false)
    {
        if (!CanTranslateCurrentPage) return;

        bool keepPrevious = retryGpu || (_hasSkippedTranslation && image == _attemptedTranslationImage);
        if (!keepPrevious)
        {
            _hasSkippedTranslation = false;
            _allTranslationsSkipped = false;
            ResetTranslationOverlay();
            TranslationText = "";
            UpdateTranslationExecution(null);
        }
        ShowTranslationSettings = false;
        bool automatic = currentImage is not null && !retryGpu;
        SetAutomaticTranslationStatus(automatic);
        IsTranslationOpen = !automatic;
        if (image is null)
        {
            TranslationStatus = "请在本页图片加载完成后重试。";
            return;
        }

        if (image.Value.IsAnimated)
        {
            TranslationStatus = "本地翻译目前支持静态图片。";
            return;
        }

        using var job = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _attemptedTranslationImage = image;
        _automaticTranslationJob = automatic;
        _translationJob = job;
        IsTranslationRunning = true;
        TranslationStatus = retryGpu ? "正在重试 GPU…" : "正在本机识别并翻译…";
        try
        {
            // GPU 重试由读者主动发起，但只切换设备，保留上次成功请求的语言判定。
            bool filter = retryGpu ? _usedAutomaticFilter : automatic;
            var context = new MangaTranslationPageContext(_translationReader, CurrentPageNumber, scene, filter)
            {
                DeferPreparation = filter && (HasNonJapaneseHint(_source.LanguageHint) ||
                    _lastSkippedPage == CurrentPageNumber - 1 || _lastSkippedPage == CurrentPageNumber),
            };
            MangaTranslationResponse result = await _translatePage(image.Value, context, job.Token, retryGpu);
            if (_translationJob != job) return;
            if (job.IsCancellationRequested)
            {
                TranslationStatus = "已取消翻译。";
                return;
            }

            if (currentImage is not null && currentImage() != image)
            {
                CloseTranslation();
                return;
            }

            if (keepPrevious) ResetTranslationOverlay();
            _usedAutomaticFilter = context.Automatic;
            _hasSkippedTranslation = Array.Exists(result.Regions, static region => region.SkippedByLanguage);
            _usedTranslationScene = scene is not null;
            UpdateTranslationExecution(result);
            int reviewCount = result.OcrObservations.Count(static observation => observation.RequiresReview);
            _allTranslationsSkipped = reviewCount == 0 && _hasSkippedTranslation &&
                Array.TrueForAll(result.Regions, static region => region.SkippedByLanguage);
            _lastSkippedPage = _allTranslationsSkipped ? CurrentPageNumber : null;
            int skippedEffects = result.OcrObservations.Count(static observation => observation.IsOutsideBubbleSoundEffect);
            if (result.Regions.Length == 0 && reviewCount == 0 && skippedEffects == 0)
            {
                TranslationText = "";
                TranslationStatus = "本页未识别到文字。";
                return;
            }

            var text = new StringBuilder();
            var overlays = new List<MangaTranslationOverlayRegion>(result.Regions.Length);
            int translatedCount = 0;
            var panelOnlyBounds = new List<Rect>();
            var coveredObservations = new HashSet<int>();
            var coveredDetections = new HashSet<int>();
            for (int i = 0; i < result.Regions.Length; i++)
            {
                if (i != 0) text.AppendLine().AppendLine();
                MangaTranslationRegion region = result.Regions[i];
                text.Append(i + 1).Append("  ").AppendLine(region.SourceText);
                AppendContextSources(text, region.ContextSources);
                if (string.IsNullOrWhiteSpace(region.TranslatedText))
                {
                    text.Append(region.Review switch
                    {
                        MangaTranslationRegionReview.AlreadyChinese => "疑似中文，已跳过自动翻译。",
                        MangaTranslationRegionReview.NonJapanese => "未发现明确的日语对白，已跳过自动翻译。",
                        MangaTranslationRegionReview.Unchanged => "译文与原文相同",
                        MangaTranslationRegionReview.SourceLanguageResidue => "输出疑似仍为日语，待复核",
                        MangaTranslationRegionReview.SymbolOnly => "输出只有标点或符号，待复核",
                        _ => "未生成译文，待复核",
                    });
                    if (region.RejectedOutput is { Length: > 0 } draft && region.Review != MangaTranslationRegionReview.Unchanged)
                        text.AppendLine().Append("模型草稿 ").Append(draft);
                    continue;
                }

                text.Append(region.TranslatedText);
                if (region.Review == MangaTranslationRegionReview.Duplicate)
                {
                    text.AppendLine().Append("疑似重复译文，待复核");
                    continue;
                }
                translatedCount++;
                if (region.Width > 0 && region.Height > 0)
                {
                    var sourceBounds = new Rect(region.X, region.Y, region.Width, region.Height);
                    if (IsOversizedGraphicText(result, region, sourceBounds))
                    {
                        text.AppendLine().Append("为避免遮挡画面，仅在双语文本显示。");
                        panelOnlyBounds.Add(sourceBounds);
                        continue;
                    }

                    Rect? safeTextBounds = GetOverlaySpace(result, region, coveredObservations, coveredDetections,
                        out Rect? balancedBounds, out var sourceMasks);
                    overlays.Add(new MangaTranslationOverlayRegion(sourceBounds, region.TranslatedText)
                    {
                        SafeTextBounds = safeTextBounds,
                        BalancedTextBounds = balancedBounds,
                        SourceMasks = sourceMasks,
                        PaperGray = region.BubbleInterior is null ? region.Paper?.Gray : null,
                        PaperRgb = region.Paper?.Rgb,
                        PaperObstacles = region.Paper?.Obstacles,
                    });
                }
            }

            foreach (MangaOcrObservation observation in result.OcrObservations)
            {
                if (!observation.RequiresReview && !observation.IsOutsideBubbleSoundEffect) continue;
                if (text.Length > 0) text.AppendLine().AppendLine();
                if (observation.IsOutsideBubbleSoundEffect)
                {
                    text.AppendLine(observation.Text).Append("泡外音效，已跳过翻译。");
                    continue;
                }
                MangaOcrPoint point = observation.Polygon[0];
                text.Append("待核对 #").Append(observation.Id)
                    .Append(" · 位置 ").Append((int)point.X).Append(", ").Append((int)point.Y)
                    .AppendLine();
                if (observation.Review == MangaOcrReview.Truncated)
                    text.AppendLine("识别达到长度上限。");
                text.Append(observation.Text.Length == 0 ? "未识别出文字" : observation.Text);
            }

            TranslationText = text.ToString();
            if (overlays.Count > 0)
            {
                TranslationStatus = reviewCount > 0
                    ? $"已翻译 {overlays.Count} 个区块，{reviewCount} 个识别区块待核对。泡内排不下的译文会尝试贴着气泡向外排。"
                    : $"已翻译 {overlays.Count} 个区块。泡内排不下的译文会尝试贴着气泡向外排，完整译文见双语文本。";
                if (panelOnlyBounds.Count > 0)
                    TranslationStatus += $"另有 {panelOnlyBounds.Count} 个区块仅在双语文本显示。";
                Rect[] protectedBounds = result.OcrObservations
                    .Where(observation => !coveredObservations.Contains(observation.Id))
                    .Select(observation => BoundsOf(observation.Polygon))
                    .Concat(result.RawDetections.Where(detection => !coveredDetections.Contains(detection.Id))
                        .Select(detection => BoundsOf(detection.Polygon)))
                    .Concat(panelOnlyBounds)
                    .ToArray();
                _translationOverlay = new MangaTranslationOverlay(result.Width, result.Height, overlays, result.TargetLanguage)
                {
                    ImageSource = image.Value,
                    ProtectedImageBounds = protectedBounds,
                };
                _showTranslatedImage = true;
                IsTranslationOpen = !automatic && (reviewCount > 0 || HasTranslationGpuFallback || retryGpu);
                PublishTranslationOverlay();
            }
            else
            {
                TranslationStatus = reviewCount > 0
                    ? $"有 {reviewCount} 个识别区块待核对。"
                    : skippedEffects > 0 && result.Regions.Length == 0
                    ? $"本页 {skippedEffects} 个泡外音效已跳过翻译。"
                    : _allTranslationsSkipped
                    ? "本页未发现需要翻译的日语，可手动翻译本页。"
                    : panelOnlyBounds.Count > 0
                    ? $"已翻译 {translatedCount} 个区块，为避免遮挡画面，仅在双语文本显示。"
                    : translatedCount > 0
                    ? $"已翻译 {translatedCount} 个区块"
                    : "本页未生成可显示的译文，可核对下方的识别结果。";
            }
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (_translationJob == job) TranslationStatus = "已取消翻译。";
        }
        catch (MangaTranslationException ex)
        {
            if (_translationJob == job)
            {
                TranslationStatus = ex.Message;
                ShowTranslationSettings = ex.RequiresSetup;
            }
        }
        catch (Exception ex)
        {
            _services.Log.Warn("漫画翻译失败：" + ex.GetType().Name);
            if (_translationJob == job) TranslationStatus = "本页翻译失败，请重新加载图片或检查本地翻译后端。";
        }
        finally
        {
            if (_translationJob == job)
            {
                _translationJob = null;
                _automaticTranslationJob = false;
                IsTranslationRunning = false;
                AutoTranslationRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    [RelayCommand]
    private void CancelTranslation()
    {
        if (_translationJob is null) return;
        TranslationStatus = "正在取消翻译…";
        _translationJob.Cancel();
    }

    [RelayCommand]
    private void ToggleTranslationImage()
    {
        if (!HasImageTranslation) return;
        _showTranslatedImage = !_showTranslatedImage;
        PublishTranslationOverlay();
    }

    [RelayCommand]
    private void OpenTranslationText()
    {
        if (HasTranslationResult) IsTranslationOpen = true;
    }

    [RelayCommand]
    internal void CloseTranslationPanel()
    {
        if (HasTranslationResult) IsTranslationOpen = false;
        else
        {
            var attemptedImage = _attemptedTranslationImage;
            CloseTranslation();
            _attemptedTranslationImage = attemptedImage;
        }
    }

    private void OnTranslationPreferencesChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ResetTranslationPreferences);
            return;
        }

        ResetTranslationPreferences();
    }

    private void ResetTranslationPreferences()
    {
        if (_disposed) return;
        _lastSkippedPage = null;
        CloseTranslation();
        OnPropertyChanged(nameof(SupportsTranslationScene));
        OnPropertyChanged(nameof(CanRetryWithTranslationScene));
        AutoTranslationRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnReaderAutoTranslationChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(AutoTranslateReaderPages));
        OnPropertyChanged(nameof(AutomaticTranslationStatus));
        if (!AutoTranslateReaderPages)
        {
            CancelAutomaticTranslation();
            SetAutomaticTranslationStatus(false);
        }
        else if (!IsTranslationRunning && !HasTranslationResult)
        {
            _attemptedTranslationImage = null;
        }

        AutoTranslationRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SetAutomaticTranslationStatus(bool value)
    {
        if (_automaticTranslationStatus == value) return;
        _automaticTranslationStatus = value;
        OnPropertyChanged(nameof(AutomaticTranslationStatus));
        OnPropertyChanged(nameof(ShowAutomaticTranslationSettings));
    }

    internal void CancelAutomaticTranslation()
    {
        if (_automaticTranslationJob) CloseTranslation();
    }

    internal void CloseTranslation()
    {
        var job = _translationJob;
        _translationJob = null;
        _automaticTranslationJob = false;
        _attemptedTranslationImage = null;
        _usedAutomaticFilter = false;
        _hasSkippedTranslation = false;
        _allTranslationsSkipped = false;
        job?.Cancel();
        IsTranslationRunning = false;
        SetAutomaticTranslationStatus(false);
        IsTranslationOpen = false;
        TranslationStatus = "";
        TranslationText = "";
        UpdateTranslationExecution(null);
        _usedTranslationScene = false;
        TranslationScene = "";
        ShowTranslationSettings = false;
        ResetTranslationOverlay();
    }

    private void ResetTranslationOverlay()
    {
        if (_translationOverlay is null) return;
        _translationOverlay = null;
        _showTranslatedImage = false;
        PublishTranslationOverlay();
    }

    private void UpdateTranslationExecution(MangaTranslationResponse? result)
    {
        bool fromCache = result?.FromCache == true;
        bool cacheChanged = _translationExecutionFromCache != fromCache;
        _translationExecutionFromCache = fromCache;
        string details = "";
        bool fallback = false;
        if (result is { Execution.Length: > 0 })
        {
            var text = new StringBuilder();
            bool isJmanga = result.ModelId == MangaTranslationModelOption.JMangaId;
            if (fromCache) text.AppendLine("复用缓存，以下为原执行记录。").AppendLine();
            foreach (MangaStageExecution stage in result.Execution)
            {
                string model = stage.Stage switch
                {
                    MangaInferenceStage.Detection => "检测 · PP-OCRv6 Manga",
                    MangaInferenceStage.Recognition => $"识别 · {result.Recognition.Name}",
                    MangaInferenceStage.Bubble => "气泡分组 · BubblePop",
                    MangaInferenceStage.Translation when isJmanga => "翻译 · JMangaTranslator-Fast",
                    MangaInferenceStage.Translation when result.ModelId == MangaTranslationModelOption.HyMangaId => "翻译 · Hy-MT2 漫画日中微调",
                    _ => "翻译",
                };
                string cpuBackend = stage.Stage == MangaInferenceStage.Recognition ||
                    stage.Stage == MangaInferenceStage.Translation && !isJmanga ? "ggml CPU" : "ONNX Runtime CPU";
                string backend = stage.Provider switch
                {
                    MangaExecutionProvider.DirectMl => "DirectML",
                    MangaExecutionProvider.Vulkan => "Vulkan",
                    MangaExecutionProvider.Mixed => MangaDevicePolicy.PreferredProvider(stage.Stage, isJmanga) == MangaExecutionProvider.Vulkan
                        ? $"Vulkan → {cpuBackend}" : $"DirectML → {cpuBackend}",
                    _ => cpuBackend,
                };
                string elapsed = stage.Milliseconds switch
                {
                    < 1 => "< 1 ms",
                    < 1000 => $"{stage.Milliseconds:F0} ms",
                    _ => $"{stage.Milliseconds / 1000:F2} s",
                };
                text.AppendLine(model).Append(backend);
                if (stage.GpuName is { Length: > 0 } gpu) text.Append(" · ").Append(gpu);
                text.Append(" · ").AppendLine(elapsed);
                if (stage.Fallback is { } reason)
                {
                    fallback = true;
                    text.AppendLine(reason switch
                    {
                        MangaGpuFailure.Unavailable => "已切换到 CPU，GPU 或驱动不可用。",
                        MangaGpuFailure.OutOfMemory => "已切换到 CPU，GPU 显存不足。",
                        MangaGpuFailure.DeviceLost => "已切换到 CPU，GPU 设备连接已丢失。",
                        _ => "已切换到 CPU，GPU 推理失败。",
                    });
                }
                text.AppendLine();
            }
            details = text.ToString().TrimEnd();
        }
        if (SetProperty(ref _translationExecutionDetails, details, nameof(TranslationExecutionDetails)))
        {
            OnPropertyChanged(nameof(HasTranslationExecution));
            OnPropertyChanged(nameof(HasTranslationResult));
        }
        if (SetProperty(ref _hasTranslationGpuFallback, fallback, nameof(HasTranslationGpuFallback)) || cacheChanged)
            OnPropertyChanged(nameof(AutomaticTranslationStatus));
    }

    internal static Rect? GetOverlaySpace(MangaTranslationResponse page, MangaTranslationRegion region,
        HashSet<int> coveredObservations, HashSet<int> coveredDetections, out Rect? balanced,
        out MangaTranslationMask[]? sourceMasks)
    {
        sourceMasks = null;
        balanced = null;
        if (region.SourceRegionIds.Length == 0) return null;
        var source = new Rect(region.X, region.Y, region.Width, region.Height);
        var masks = new MangaTranslationMask[region.SourceRegionIds.Length];
        var ownedDetections = new HashSet<int>();

        for (int i = 0; i < region.SourceRegionIds.Length; i++)
        {
            int id = region.SourceRegionIds[i];
            if (id < 1 || id > page.OcrObservations.Length) return null;
            MangaOcrObservation observation = page.OcrObservations[id - 1];
            masks[i] = new MangaTranslationMask(BoundsOf(observation.Polygon), observation.Polygon);
            ownedDetections.UnionWith(observation.OriginalDetectionIds);
        }

        // 气泡只决定文字能扩排到哪里。没有气泡或避让失败时仍应逐框遮字，保留列间原画。
        sourceMasks = masks;
        coveredObservations.UnionWith(region.SourceRegionIds);
        Rect? area = GetBounds(region.BubbleInterior ?? region.Paper?.Bounds);
        balanced = GetBounds(region.BalancedBubbleInterior);

        foreach (MangaOcrObservation observation in page.OcrObservations)
        {
            if (region.SourceRegionIds.Contains(observation.Id)) continue;
            Rect polygon = BoundsOf(observation.Polygon);
            // 已被本区原字罩住的重复低置信框仍在双语面板可查，但不应阻断排版。
            if (observation.RequiresReview && CoveredByMask(masks, polygon))
            {
                coveredObservations.Add(observation.Id);
                foreach (int id in observation.OriginalDetectionIds)
                {
                    // 原始检测框可能大于校正后的复核框，仍要单独检查包含关系。
                    if (id < 1 || id > page.RawDetections.Length) continue;
                    MangaOcrDetection raw = page.RawDetections[id - 1];
                    Rect rawBounds = BoundsOf(raw.Polygon);
                    if (raw.Id == id && CoveredByMask(masks, rawBounds))
                        ownedDetections.Add(id);
                }
                continue;
            }
            area = Clip(area, polygon);
            balanced = Clip(balanced, polygon);
        }

        coveredDetections.UnionWith(ownedDetections);
        if (area is null && balanced is null) return null;
        foreach (MangaOcrDetection detection in page.RawDetections)
        {
            if (ownedDetections.Contains(detection.Id)) continue;
            Rect polygon = BoundsOf(detection.Polygon);
            area = Clip(area, polygon);
            balanced = Clip(balanced, polygon);
            if (area is null && balanced is null) return null;
        }

        return area;

        static bool CoveredByMask(MangaTranslationMask[] masks, Rect bounds)
        {
            foreach (MangaTranslationMask mask in masks)
                if (mask.Contains(bounds)) return true;
            return false;
        }

        static Rect? GetBounds(MangaOcrLayoutBounds? bounds) =>
            bounds is { } value ? new Rect(value.X, value.Y, value.Width, value.Height) : null;
        Rect? Clip(Rect? candidate, Rect obstacle) =>
            candidate is { } available ? MangaTranslationOverlay.SpaceBeside(available, source, obstacle) : null;
    }

    private static void AppendContextSources(StringBuilder text, MangaTranslationContextSources context)
    {
        if (context == MangaTranslationContextSources.None) return;
        var sources = new List<string>(3);
        if ((context & MangaTranslationContextSources.NearbyDialogue) != 0) sources.Add("同页对白");
        if ((context & MangaTranslationContextSources.PreviousPage) != 0) sources.Add("上一相邻页对白");
        if ((context & MangaTranslationContextSources.Scene) != 0) sources.Add("本页手填场景");
        text.Append("参考语境  ").AppendJoin("、", sources).AppendLine();
    }

    private static bool IsOversizedGraphicText(MangaTranslationResponse page, MangaTranslationRegion region, Rect source)
    {
        int glyphs = 0;
        foreach (Rune symbol in region.SourceText.EnumerateRunes())
            if (Rune.IsLetterOrDigit(symbol) && ++glyphs > 5) return false;
        if (glyphs == 0) return false;

        // 原字周围确有足够的泡内留白时，仍允许显示正常对白，但绘制层始终限制字高和白底。
        if (region.BubbleInterior is { } bounds && bounds.Width >= source.Width * 1.2 &&
            bounds.Height >= source.Height * 1.2 && new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height).Contains(source))
            return false;

        double span = Math.Min(source.Width, source.Height);
        double radius = Math.Max(source.Width, source.Height);
        var nearby = new Rect(source.X - radius, source.Y - radius, source.Width + 2 * radius, source.Height + 2 * radius);
        bool hasSmallerText = false;
        foreach (MangaOcrObservation observation in page.OcrObservations)
        {
            if (observation.RequiresReview || observation.IsOutsideBubbleSoundEffect ||
                Array.IndexOf(region.SourceRegionIds, observation.Id) >= 0) continue;
            Rect other = BoundsOf(observation.Polygon);
            if (!nearby.Intersects(other)) continue;
            double reference = Math.Min(other.Width, other.Height);
            if (reference <= 0) continue;
            if (reference >= span / 2) return false;
            if (reference <= span / 4) hasSmallerText = true;
        }
        return hasSmallerText;
    }

    private static Rect BoundsOf(MangaOcrPoint[] polygon)
    {
        float left = polygon[0].X, right = left;
        float top = polygon[0].Y, bottom = top;
        foreach (MangaOcrPoint point in polygon.AsSpan(1))
        {
            left = Math.Min(left, point.X);
            right = Math.Max(right, point.X);
            top = Math.Min(top, point.Y);
            bottom = Math.Max(bottom, point.Y);
        }
        return new Rect(left, top, (double)right - left, (double)bottom - top);
    }

    private void PublishTranslationOverlay()
    {
        OnPropertyChanged(nameof(ActiveTranslationOverlay));
        OnPropertyChanged(nameof(HasImageTranslation));
        OnPropertyChanged(nameof(TranslationImageButtonText));
        UpdateTranslationOverlayItems();
    }

    private void UpdateTranslationOverlayItems()
    {
        if (_index < _continuousItems.Count) _continuousItems[_index].TranslationOverlay = ActiveTranslationOverlay;
        if (_index < _horizontalItems.Count) _horizontalItems[_index].TranslationOverlay = ActiveTranslationOverlay;
    }
}
