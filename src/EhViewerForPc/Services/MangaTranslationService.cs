using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Services;

internal readonly record struct ReaderTranslationImage(string Path, long Length, DateTime ModifiedUtc, bool IsAnimated = false)
{
    public static ReaderTranslationImage? TryCapture(string path, FileStream stream)
    {
        try
        {
            return new ReaderTranslationImage(path, stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 无法取得文件版本时仍可阅读，翻译需要能确认是同一份图片。
            return null;
        }
    }

    public bool Matches(FileStream stream) => TryCapture(Path, stream) is { } current &&
        Length == current.Length && ModifiedUtc == current.ModifiedUtc;

    public FileStream? TryOpenCurrentSource()
    {
        // 用同一个句柄校验和读取，允许下载原子替换目录项，同时阻止原地写入此输入。
        FileStream source = ImageDecoder.OpenRead(Path, FileShare.Read | FileShare.Delete);
        if (Matches(source)) return source;
        source.Dispose();
        return null;
    }
}

internal readonly record struct MangaTranslationPageContext(Guid Reader, int Page, string? Scene = null, bool Automatic = false)
{
    internal const int MaximumSceneLength = 160;
    internal bool DeferPreparation { get; init; }

    internal MangaTranslationService.PageCacheKey? GetCacheKey(ReaderTranslationImage image, MangaTranslationBackendPaths resources) =>
        resources.Model.IsJmanga || Reader == Guid.Empty ? new(image, resources, Automatic) : null;
}

internal sealed class MangaTranslationService(AppPaths paths, ImageDecoder decoder, LogService log,
    MangaTranslationBackendService backend, Func<MangaTranslationPreferences> getPreferences) : IDisposable
{
    private const int CachedPages = 8;
    private static readonly TimeSpan CpuIdleTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GpuIdleTimeout = TimeSpan.FromSeconds(60);
    internal const int MaxResponseBytes = 512 * 1024;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Task _lastJob = Task.CompletedTask;
    private bool _disposed;
    private readonly LinkedList<CachedPage> _cachedPages = new();
    private Timer? _idleTimer;
    private long _lastWorkerUse;
    private TimeSpan _workerIdleTimeout = CpuIdleTimeout;
    private MangaTranslationConnection? _worker;
    private Guid _workerReader;

    // 手动可强制翻译非日语区块；两种模式的结果都不能越过另一种模式的判定。
    internal readonly record struct PageCacheKey(ReaderTranslationImage Image, MangaTranslationBackendPaths Resources, bool Automatic);
    private sealed record CachedPage(PageCacheKey Key, MangaTranslationResponse Result);

    public Task<MangaTranslationResponse> TranslateAsync(ReaderTranslationImage image, CancellationToken token,
        MangaTranslationPageContext context = default, bool retryGpu = false)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            MangaTranslationPreferences preferences = getPreferences();
            if (preferences.Model is null)
                return Task.FromException<MangaTranslationResponse>(
                    new MangaTranslationException(MangaTranslationBackendService.NoTranslationModelMessage, requiresSetup: true));
            Task previous = _lastJob;
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _lastJob = completed.Task;
            return Task.Run(async () =>
            {
                try
                {
                    // 快速翻页后可立即提交新页，等上一项推理完成取消后再启动新一页。
                    await previous.ConfigureAwait(false);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                    timeout.Token.ThrowIfCancellationRequested();
                    timeout.CancelAfter(TimeSpan.FromMinutes(5));
                    try
                    {
                        return await TranslateCoreAsync(image, preferences, context, retryGpu, timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && !_lifetime.IsCancellationRequested)
                    {
                        throw new MangaTranslationException("本页翻译超时，请重试。");
                    }
                }
                finally
                {
                    lock (_gate)
                    {
                        completed.SetResult();
                        if (!_disposed && ReferenceEquals(_lastJob, completed.Task) && _worker is not null)
                        {
                            _idleTimer ??= new Timer(static state => ((MangaTranslationService)state!).ReleaseIdleWorker(),
                                this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                            TimeSpan remaining = _workerIdleTimeout - Stopwatch.GetElapsedTime(_lastWorkerUse);
                            _idleTimer.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
                        }
                    }
                }
            });
        }
    }

    private async Task<MangaTranslationResponse> TranslateCoreAsync(ReaderTranslationImage image, MangaTranslationPreferences preferences,
        MangaTranslationPageContext context, bool retryGpu, CancellationToken token)
    {
        MangaTranslationBackendPaths resources;
        try
        {
            if (!MangaTranslationBackendService.HasNativeLibraries())
                throw new MangaTranslationException(MangaTranslationBackendService.MissingNativeLibrariesMessage, requiresSetup: true);
            resources = await backend.ResolveForTranslationAsync(preferences.ModelDirectory, preferences.Model, token)
                .ConfigureAwait(false) ??
                throw new MangaTranslationException("本地翻译模型尚未就绪，请在漫画翻译设置中下载或校验。", requiresSetup: true);
        }
        catch (MangaTranslationException)
        {
            await StopWorkerAsync().ConfigureAwait(false);
            throw;
        }

        MangaRestoredPageContext? restored = null;
        if (_worker is { } existing)
        {
            bool matches = existing.Matches(resources) && _workerReader == context.Reader;
            if (matches && retryGpu) restored = existing.CapturePriorPage(context);
            if (!matches || retryGpu) await StopWorkerAsync().ConfigureAwait(false);
        }

        // JManga 单气泡结果不依赖会话语境，可按源图和模型版本复用。
        PageCacheKey? key = context.GetCacheKey(image, resources);
        string inputRoot = Path.GetFullPath(Path.Combine(paths.MangaTranslationDirectory, "input"));
        if (!IsLocalInputDirectory(inputRoot))
        {
            throw new MangaTranslationException("本页翻译需要本机磁盘上的实际应用数据目录。请检查数据目录设置后重试。");
        }

        string jobDirectory = Path.GetFullPath(Path.Combine(inputRoot, Guid.NewGuid().ToString("N")));
        string snapshot = Path.Combine(jobDirectory, "page.png");
        bool createdJobDirectory = false;
        try
        {
            for (LinkedListNode<CachedPage>? item = key.HasValue && !retryGpu ? _cachedPages.First : null; item is not null; item = item.Next)
            {
                CachedPage cached = item.Value;
                if (cached.Key != key) continue;
                using FileStream source = OpenCurrentSource(image);
                token.ThrowIfCancellationRequested();
                _cachedPages.Remove(item);
                _cachedPages.AddFirst(item);
                return cached.Result with { FromCache = true };
            }

            Directory.CreateDirectory(jobDirectory);
            createdJobDirectory = true;
            int width;
            int height;
            using (DecodedImage decoded = DecodeSnapshot(image, token))
            {
                token.ThrowIfCancellationRequested();
                using var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                decoded.Bitmap.Save(output, PngBitmapEncoderOptions.Default);
                width = decoded.DecodedWidth;
                height = decoded.DecodedHeight;
            }

            MangaTranslationResponse result = await RunWorkerAsync(snapshot, width, height, resources, context, restored, token)
                .ConfigureAwait(false);

            if (key is { } cacheKey && Array.TrueForAll(result.Execution, static stage => stage.Fallback is null) &&
                Array.TrueForAll(result.Regions, static region => region.Review == MangaTranslationRegionReview.None || region.SkippedByLanguage) &&
                !Array.Exists(result.OcrObservations, static observation => observation.RequiresReview))
            {
                _cachedPages.AddFirst(new CachedPage(cacheKey, result));
                if (_cachedPages.Count > CachedPages) _cachedPages.RemoveLast();
            }
            return result;
        }
        catch (FileNotFoundException)
        {
            throw new MangaTranslationException("本页图片已不可用，请重新打开这一页。");
        }
        catch (DirectoryNotFoundException)
        {
            throw new MangaTranslationException("本页图片已不可用，请重新打开这一页。");
        }
        catch (UnauthorizedAccessException)
        {
            throw new MangaTranslationException("本页翻译无法写入暂存目录，请检查应用数据目录权限。");
        }
        finally
        {
            // 页图暂存于独占的一级目录，工作进程确认处理结束后再清理。
            if (createdJobDirectory && PathIdentity.Comparer.Equals(Path.GetDirectoryName(jobDirectory), inputRoot))
            {
                try { Directory.Delete(jobDirectory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log.Warn("漫画翻译临时文件清理失败：" + ex.GetType().Name);
                }
            }
        }
    }

    private async Task<MangaTranslationResponse> RunWorkerAsync(string snapshot, int width, int height,
        MangaTranslationBackendPaths resources, MangaTranslationPageContext context, MangaRestoredPageContext? restored, CancellationToken token)
    {
        var retries = new MangaWorkerRecoveryBudget();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (_worker is null)
            {
                _worker = new MangaTranslationConnection(MangaTranslationWorker.CreateStartInfo(snapshot, resources,
                    persistent: true, recoverOnCpu: retries.CpuStages, allowConcurrentPreparation: retries.AllowConcurrentPreparation),
                    resources);
                _workerReader = context.Reader;
                _workerIdleTimeout = CpuIdleTimeout;
            }
            try
            {
                MangaTranslationResponse result = await _worker.TranslateAsync(snapshot, width, height, token, context, restored)
                    .ConfigureAwait(false);
                if (result.ModelId != resources.Model.Id || result.TargetLanguage != MangaTranslationWorker.TargetLanguage)
                    throw InvalidResponse();

                _workerIdleTimeout = Array.Exists(result.Execution, static stage => stage.Provider != MangaExecutionProvider.Cpu)
                    ? GpuIdleTimeout : CpuIdleTimeout;
                _lastWorkerUse = Stopwatch.GetTimestamp();
                return result;
            }
            catch (MangaWorkerRecoveryException ex)
            {
                restored ??= _worker.CapturePriorPage(context);
                await StopWorkerAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!retries.TrySchedule(ex.RecoverOnCpu)) throw new MangaTranslationException(ex.Message);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested && _worker.IsUsable)
            {
                _lastWorkerUse = Stopwatch.GetTimestamp();
                throw;
            }
            catch
            {
                await StopWorkerAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    internal static bool IsLocalInputDirectory(string path) => MangaTranslationBackendService.IsLocalDirectory(path);

    private DecodedImage DecodeSnapshot(ReaderTranslationImage image, CancellationToken token)
    {
        using FileStream source = OpenCurrentSource(image);
        return decoder.DecodeReaderImage(image.Path, source, token);
    }

    private static FileStream OpenCurrentSource(ReaderTranslationImage image) => image.TryOpenCurrentSource() ??
        throw new MangaTranslationException("本页图片已变更，请重新打开这一页。");

    internal static MangaTranslationException WorkerError(int code) => new(code switch
    {
        MangaTranslationWorker.ResourcesUnavailable => "本地翻译资源不完整，请检查模型设置与发行包。",
        MangaTranslationWorker.InvalidImage => "本页图片无法识别，或超出翻译后端的大小限制。",
        MangaTranslationWorker.OcrFailed => "文字识别失败，请检查图像与所选模式的本地推理库。",
        MangaTranslationWorker.TranslationFailed => "本地翻译失败，请检查所选模型和计算设备。",
        _ => "本地漫画翻译后端运行失败。",
    }, requiresSetup: code == MangaTranslationWorker.ResourcesUnavailable);

    internal static MangaTranslationResponse ParseResponse(string json, int width, int height)
    {
        MangaTranslationResponse? result;
        try { result = JsonSerializer.Deserialize(json, MangaTranslationJsonContext.Default.MangaTranslationResponse); }
        catch (JsonException) { throw InvalidResponse(); }
        if (result is not { SchemaVersion: MangaTranslationResponse.CurrentSchemaVersion, Regions: not null } ||
            result.Width != width || result.Height != height || result.Regions.Length > 120 ||
            !HasValidContextSources(result.ContextSources))
            throw InvalidResponse();

        bool valid = Array.TrueForAll(result.Regions, region => region?.SourceText is not null && region.TranslatedText is not null &&
            region.HasValidBounds(width, height) && region.HasValidBubbleInterior(width, height) &&
            HasValidContextSources(region.ContextSources) && Enum.IsDefined(region.Review) && Enum.IsDefined(region.ParallelText) &&
            region.RejectedOutput is null or { Length: <= 512 });
        if (!valid || result.OcrObservations is not { Length: <= 120 } || result.RawDetections is not { Length: <= 120 } ||
            !HasValidExecution(result))
            throw InvalidResponse();
        for (int i = 0; i < result.RawDetections.Length; i++)
        {
            MangaOcrDetection detection = result.RawDetections[i];
            if (detection is null || detection.Id != i + 1 || !HasValidPolygon(detection.Polygon, width, height) ||
                !(detection.Confidence is >= 0 and <= 1))
                throw InvalidResponse();
        }
        for (int i = 0; i < result.Regions.Length; i++)
        {
            if (result.Regions[i].Id != i + 1) throw InvalidResponse();
        }
        for (int i = 0; i < result.OcrObservations.Length; i++)
        {
            MangaOcrObservation observation = result.OcrObservations[i];
            if (observation is null || observation.Id != i + 1 ||
                !HasValidPolygon(observation.Polygon, width, height) ||
                observation.OriginalDetectionIds is null ||
                observation.OriginalDetectionIds.Length > result.RawDetections.Length ||
                (result.RawDetections.Length > 0 && observation.OriginalDetectionIds.Length == 0) ||
                !(observation.DetectionConfidence is >= 0 and <= 1) ||
                !Enum.IsDefined(observation.Direction) || !HasValidObservationReview(observation) ||
                (observation.IsOutsideBubbleSoundEffect && (observation.BubbleInstanceId is not null || observation.RequiresReview)))
                throw InvalidResponse();
            foreach (int id in observation.OriginalDetectionIds)
                if (id < 1 || id > result.RawDetections.Length) throw InvalidResponse();
        }
        Span<bool> usedRegionIds = stackalloc bool[result.OcrObservations.Length];
        usedRegionIds.Clear();
        foreach (MangaTranslationRegion region in result.Regions)
        {
            if (region.SourceRegionIds is null ||
                (result.OcrObservations.Length > 0 && region.SourceRegionIds.Length == 0))
                throw InvalidResponse();
            foreach (int id in region.SourceRegionIds)
            {
                if (id < 1 || id > result.OcrObservations.Length || usedRegionIds[id - 1] ||
                    result.OcrObservations[id - 1].RequiresReview || result.OcrObservations[id - 1].IsOutsideBubbleSoundEffect)
                    throw InvalidResponse();
                usedRegionIds[id - 1] = true;
            }
        }
        return result;
    }

    private static bool HasValidExecution(MangaTranslationResponse response)
    {
        if (response.Execution is not { Length: > 0 and <= 4 }) return false;
        int seen = 0;
        bool isJmanga = response.ModelId == MangaTranslationModelOption.JMangaId;
        foreach (MangaStageExecution execution in response.Execution)
        {
            if (execution is null || !Enum.IsDefined(execution.Stage) || !double.IsFinite(execution.Milliseconds) ||
                execution.Milliseconds < 0 || execution.GpuName is { Length: > 160 } ||
                (execution.GpuName is { } name && (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))))
                return false;

            int mask = 1 << (int)execution.Stage;
            if ((seen & mask) != 0) return false;
            seen |= mask;

            MangaExecutionProvider preferred = MangaDevicePolicy.PreferredProvider(execution.Stage, isJmanga);
            if (execution.Provider == preferred)
            {
                if (execution.Fallback is not null) return false;
            }
            else
            {
                if (execution.Fallback is not { } failure || !Enum.IsDefined(failure)) return false;
                if (execution.Provider == MangaExecutionProvider.Cpu)
                {
                    if (execution.GpuName is not null) return false;
                }
                else if (execution.Provider != MangaExecutionProvider.Mixed ||
                    execution.Stage is MangaInferenceStage.Detection or MangaInferenceStage.Bubble)
                    return false;
            }
        }

        bool HasStage(MangaInferenceStage stage) => (seen & (1 << (int)stage)) != 0;
        return HasStage(MangaInferenceStage.Detection) &&
            (HasStage(MangaInferenceStage.Recognition) == (response.OcrObservations.Length != 0)) &&
            (HasStage(MangaInferenceStage.Bubble) ? response.OcrObservations.Length > 0 :
                !Array.Exists(response.OcrObservations, static observation => observation is { IsOutsideBubbleSoundEffect: true })) &&
            (HasStage(MangaInferenceStage.Translation) ? response.Regions.Length != 0 :
                Array.TrueForAll(response.Regions, static region => region.TranslatedText.Length == 0));
    }

    private static bool HasValidObservationReview(MangaOcrObservation observation) => observation.Review switch
    {
        MangaOcrReview.None => !string.IsNullOrWhiteSpace(observation.Text),
        MangaOcrReview.NoText => observation.Text is { Length: 0 },
        MangaOcrReview.Truncated => observation.Text is not null,
        _ => false,
    };

    private static bool HasValidContextSources(MangaTranslationContextSources sources) =>
        (sources & ~(MangaTranslationContextSources.NearbyDialogue | MangaTranslationContextSources.PreviousPage |
            MangaTranslationContextSources.Scene)) == 0;

    private static bool HasValidPolygon(MangaOcrPoint[]? polygon, int width, int height)
    {
        if (polygon is not { Length: 4 }) return false;
        foreach (MangaOcrPoint point in polygon)
        {
            if (!(point.X >= 0 && point.X < width && point.Y >= 0 && point.Y < height)) return false;
        }
        return true;
    }

    internal static MangaTranslationException InvalidResponse() => new("本地漫画翻译后端返回了无法使用的结果。");

    internal void RequestWorkerRelease()
    {
        lock (_gate)
        {
            if (_disposed) return;
            QueueWorkerRelease();
        }
    }

    private void ReleaseIdleWorker()
    {
        lock (_gate)
        {
            if (_disposed || !_lastJob.IsCompleted) return;
            TimeSpan remaining = _workerIdleTimeout - Stopwatch.GetElapsedTime(_lastWorkerUse);
            if (remaining > TimeSpan.Zero)
            {
                _idleTimer?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            QueueWorkerRelease();
        }
    }

    // 和页请求共用同一条任务链，先等在途快照和原生调用收尾，再关闭工作进程。
    private void QueueWorkerRelease()
    {
        _idleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Task pending = _lastJob;
        _lastJob = Task.Run(async () =>
        {
            await pending.ConfigureAwait(false);
            await StopWorkerAsync().ConfigureAwait(false);
        });
    }

    private async Task StopWorkerAsync()
    {
        MangaTranslationConnection? worker = _worker;
        _worker = null;
        _workerReader = default;
        if (worker is null) return;
        try { await worker.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log.Warn("漫画翻译后端清理失败：" + ex.GetType().Name);
        }
    }

    public void Dispose()
    {
        Task pending;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _idleTimer?.Dispose();
            pending = _lastJob;
        }

        _lifetime.Cancel();
        try
        {
            pending.GetAwaiter().GetResult();
            StopWorkerAsync().GetAwaiter().GetResult();
        }
        finally
        {
            _cachedPages.Clear();
            _lifetime.Dispose();
        }
    }
}

internal enum MangaTranslationRegionReview
{
    None,
    EmptyOrOverLimit,
    Unchanged,
    Duplicate,
    SourceLanguageResidue,
    SymbolOnly,
    AlreadyChinese,
    NonJapanese,
}

internal sealed record MangaTranslationRegion(string SourceText, string TranslatedText,
    int X, int Y, int Width, int Height)
{
    public int Id { get; init; }
    public MangaTranslationRegionReview Review { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public MangaParallelText ParallelText { get; init; }

    [JsonIgnore]
    internal bool SkippedByLanguage => Review is MangaTranslationRegionReview.AlreadyChinese or MangaTranslationRegionReview.NonJapanese;
    public string? RejectedOutput { get; init; }
    public MangaTranslationContextSources ContextSources { get; init; }

    public int[] SourceRegionIds { get; init; } = [];
    public MangaOcrLayoutBounds? BubbleInterior { get; init; }
    public MangaOcrLayoutBounds? BalancedBubbleInterior { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MangaOcrPaper? Paper { get; init; }

    public bool HasValidBounds(int imageWidth, int imageHeight) =>
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X <= imageWidth && Y <= imageHeight &&
        Width <= imageWidth - X && Height <= imageHeight - Y;

    internal bool HasValidBubbleInterior(int imageWidth, int imageHeight) =>
        IsValidInterior(BubbleInterior, imageWidth, imageHeight) &&
        IsValidInterior(BalancedBubbleInterior, imageWidth, imageHeight) &&
        (Paper is null || (Paper is { Gray: >= 195, Bounds: { } paper } &&
            ValidPaperColor(Paper) &&
            IsValidInterior(paper, imageWidth, imageHeight) &&
            paper.X <= X && paper.Y <= Y && paper.X + paper.Width >= X + Width &&
            paper.Y + paper.Height >= Y + Height && ValidPaperObstacles(Paper.Obstacles, imageWidth, imageHeight)));

    private static bool ValidPaperColor(MangaOcrPaper paper)
    {
        if (paper.Rgb is not int rgb) return true;
        if (rgb is < 0 or > 0xffffff) return false;
        int red = rgb >> 16, green = (rgb >> 8) & 255, blue = rgb & 255;
        int gray = (299 * red + 587 * green + 114 * blue + 500) / 1000;
        return Math.Abs(gray - paper.Gray) <= 1 &&
            Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue)) <= 36;
    }

    private static bool ValidPaperObstacles(MangaOcrLayoutBounds[]? obstacles, int imageWidth, int imageHeight)
    {
        if (obstacles is null) return true;
        if (obstacles.Length > 4) return false;
        foreach (var line in obstacles)
        {
            if (line is not { X: >= 0, Y: >= 0, Width: > 0, Height: > 0 } ||
                (line.Width != 1 && line.Height != 1) ||
                line.X > imageWidth - line.Width || line.Y > imageHeight - line.Height) return false;
        }
        return true;
    }

    private bool IsValidInterior(MangaOcrLayoutBounds? candidate, int imageWidth, int imageHeight) =>
        candidate is not { } inset ||
        (inset.X >= 0 && inset.Y >= 0 && inset.Width > 0 && inset.Height > 0 &&
         inset.X <= imageWidth && inset.Y <= imageHeight &&
         inset.Width <= imageWidth - inset.X && inset.Height <= imageHeight - inset.Y &&
         inset.X < X + Width && inset.Y < Y + Height && inset.X + inset.Width > X && inset.Y + inset.Height > Y);
}

[Flags]
internal enum MangaTranslationContextSources
{
    None = 0,
    NearbyDialogue = 1,
    PreviousPage = 2,
    Scene = 4,
}

internal sealed record MangaTranslationResponse(int SchemaVersion, int Width, int Height, MangaTranslationRegion[] Regions)
{
    internal const int CurrentSchemaVersion = 4;

    public MangaStageExecution[] Execution { get; init; } = [];

    [JsonIgnore]
    public bool FromCache { get; init; }

    [JsonIgnore]
    internal MangaOcrModel Recognition { get; init; } = MangaOcrModel.Current;

    public MangaOcrDetection[] RawDetections { get; init; } = [];
    public MangaOcrObservation[] OcrObservations { get; init; } = [];
    public string ModelId { get; init; } = "";
    public MangaTranslationContextSources ContextSources { get; init; }
    public string TargetLanguage { get; init; } = "zh-CN";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MangaTranslationResponse))]
internal sealed partial class MangaTranslationJsonContext : JsonSerializerContext;
