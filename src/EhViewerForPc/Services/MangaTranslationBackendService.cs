using System.Security.Cryptography;
using System.Text;
using EhViewerForPc.Core.Storage;

namespace EhViewerForPc.Services;

internal enum MangaTranslationInstallStage
{
    Preparing,
    Connecting,
    Downloading,
    Retrying,
    Copying,
    Verifying,
    Completed,
}

internal sealed record MangaTranslationInstallProgress(string Message, double Fraction,
    MangaTranslationInstallStage Stage = MangaTranslationInstallStage.Preparing, string? FileName = null,
    long BytesReceived = 0, long TotalBytes = 0, string? SourceHost = null);

internal sealed record MangaTranslationBackendPaths(string RuntimeDirectory, string ModelDirectory, MangaTranslationModelOption Model, string ModelSignature)
{
    internal MangaOcrModel Recognition { get; init; } = MangaOcrModel.Current;
}

internal sealed class MangaTranslationException(string message, bool requiresSetup = false) : Exception(message)
{
    public bool RequiresSetup { get; } = requiresSetup;
}

internal sealed class MangaTranslationBackendService(AppPaths paths) : IDisposable
{
    internal const string MissingNativeLibrariesMessage = "此发行包缺少基础本地推理库。请重新安装或解压完整的 Windows x64 发行包。";

    internal const string NoTranslationModelMessage = "尚未选择本地翻译模型，请打开漫画翻译设置。";
    private const string OverrideVariable = "EHVIEWER_MANGA_TRANSLATION_BACKEND";
    private const string CacheVariable = "EHVIEWER_MANGA_TRANSLATION_ASSET_CACHE";
    private static readonly string[] RequiredNativeLibraries =
    [
        "ort/onnxruntime.dll", "ort/onnxruntime_providers_shared.dll",
        "ort/msvcp140.dll", "ort/msvcp140_1.dll", "ort/vcruntime140.dll", "ort/vcruntime140_1.dll",
        "gguf/llama.dll", "gguf/mtmd.dll", "gguf/ggml.dll", "gguf/ggml-base.dll",
        "gguf/ggml-cpu-x64.dll", "gguf/libomp.dll",
        "gguf/msvcp140.dll", "gguf/msvcp140_1.dll", "gguf/vcruntime140.dll", "gguf/vcruntime140_1.dll",
    ];

    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Task _install = Task.CompletedTask;
    private bool _disposed;

    // 阅读器请求由 MangaTranslationService 串行执行并在退出前等待。仅记住最近一次失败的文件快照。
    private UpgradeFailure? _failedUpgrade;

    internal sealed record UpgradeFailure(string Directory, string Signature, long? TemporaryFailureAt)
    {
        // 确定校验失败时等文件变化。短暂占用、读写失败等仅退避 30 秒，使用单调时钟。
        internal bool ShouldDelay(string directory, string signature, long now) =>
            PathIdentity.Comparer.Equals(Directory, directory) && Signature == signature &&
            (TemporaryFailureAt is null || now - TemporaryFailureAt.Value < 30_000);
    }

    private string LegacyDirectory => Path.Combine(paths.MangaTranslationDirectory, "backend");

    public string DefaultModelDirectory => Path.Combine(LegacyDirectory, "models");

    internal static string NativeDirectory => Path.Combine(AppContext.BaseDirectory, "manga-native");

    public string GetModelDirectory(string? configured)
    {
        string? external = GetLegacyOverride(configured);
        return NormalizeLocalDirectory(external is not null ? Path.Combine(external, "models") :
            string.IsNullOrWhiteSpace(configured) ? DefaultModelDirectory : configured,
            "请选择本机磁盘上的实际模型目录，目录应使用完整路径且不能经过链接或联接。");
    }

    public bool IsReady(string? configured, MangaTranslationModelOption? model = null)
    {
        try { return Resolve(configured, model)?.Recognition == MangaOcrModel.Current; }
        catch (MangaTranslationException) { return false; }
    }

    public Task InstallAsync(string? configured, IProgress<MangaTranslationInstallProgress>? progress, CancellationToken token, MangaTranslationModelOption? model = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (model is null || MangaTranslationModelOption.Find(model.Id) != model)
                throw new MangaTranslationException(NoTranslationModelMessage, requiresSetup: true);
            if (!_install.IsCompleted) throw new MangaTranslationException("本地翻译资源正在下载。");
            _install = Task.Run(async () =>
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                await InstallCoreAsync(configured, progress, cancellation.Token, model).ConfigureAwait(false);
            });
            return _install;
        }
    }

    internal MangaTranslationBackendPaths? Resolve(string? configured, MangaTranslationModelOption? model = null)
    {
        if (model is null || MangaTranslationModelOption.Find(model.Id) != model) return null;
        if (!HasNativeLibraries()) return null;
        string models = GetModelDirectory(configured);
        return ResolveVerified(models, model, MangaOcrModel.Current) ??
            (string.IsNullOrWhiteSpace(MangaOcrModel.RequestedId) ? ResolveVerified(models, model, MangaOcrModel.Official) : null);
    }

    private MangaTranslationBackendPaths? ResolveVerified(string models, MangaTranslationModelOption model, MangaOcrModel recognition)
    {
        string? signature = MangaTranslationAssetInstaller.GetModelSignature(models, model, recognition);
        return signature is not null && HasModelReceipt(models, signature, model, recognition)
            ? new MangaTranslationBackendPaths(NativeDirectory, models, model,
                MangaTranslationAssetInstaller.AddBubbleSignature(models, signature)) { Recognition = recognition } : null;
    }

    internal async Task<MangaTranslationBackendPaths?> ResolveForTranslationAsync(string? configured,
        MangaTranslationModelOption? model, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ready = Resolve(configured, model);
        if (ready is null || ready.Recognition == MangaOcrModel.Current) return ready;

        // 只有默认选择回退到同目录、同译者的有效官方版时才会走这里。校验前后均核对共享资产，
        // 既有回执不能代替 Q8 自身的 SHA-256，也不能借升级去下载文件或重新接受译者许可。
        string models = ready.ModelDirectory;
        string? signature = MangaTranslationAssetInstaller.GetModelSignature(models, ready.Model);
        if (signature is null || _failedUpgrade?.ShouldDelay(models, signature, Environment.TickCount64) == true)
            return ready;
        bool hashMismatch = false;
        try
        {
            hashMismatch = !await MangaTranslationAssetInstaller.VerifyMangaOcrAsync(models, token).ConfigureAwait(false);
            if (!hashMismatch && ResolveVerified(models, ready.Model, MangaOcrModel.Official) == ready)
            {
                await WriteModelReceiptAsync(models, signature, token, ready.Model).ConfigureAwait(false);
                _failedUpgrade = null;
                return Resolve(configured, model);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MangaTranslationException)
        {
            // 可选升级失败不影响仍然有效的官方版。文件更换或主动准备后可重新校验。
        }
        token.ThrowIfCancellationRequested();
        _failedUpgrade = new UpgradeFailure(models, signature, hashMismatch ? null : Environment.TickCount64);
        return Resolve(configured, model);
    }

    private async Task InstallCoreAsync(string? configured, IProgress<MangaTranslationInstallProgress>? progress,
        CancellationToken token, MangaTranslationModelOption model)
    {
        token.ThrowIfCancellationRequested();
        if (!HasNativeLibraries())
            throw new MangaTranslationException(MissingNativeLibrariesMessage);

        string models = GetModelDirectory(configured);
        _ = NormalizeLocalDirectory(paths.MangaTranslationDirectory, "应用数据目录必须位于本机磁盘上的实际目录。");
        string? configuredCache = Environment.GetEnvironmentVariable(CacheVariable);
        string? cache = string.IsNullOrWhiteSpace(configuredCache) ? null
            : NormalizeLocalDirectory(configuredCache, "离线资源缓存路径无效。");
        try
        {
            Directory.CreateDirectory(models);
            string? signature = MangaTranslationAssetInstaller.GetModelSignature(models, model);
            using var installer = new MangaTranslationAssetInstaller(cache, progress);
            if (signature is null || !HasModelReceipt(models, signature, model, MangaOcrModel.Current))
            {
                signature = await installer.InstallAsync(models, token, model).ConfigureAwait(false);
                await WriteModelReceiptAsync(models, signature, token, model).ConfigureAwait(false);
            }
            bool bubbleReady = await TryPrepareBubbleModelAsync(installer, models, token).ConfigureAwait(false);
            progress?.Report(new MangaTranslationInstallProgress(bubbleReady ? "本地识别与翻译模型已就绪。" :
                "本地识别与翻译模型已就绪，气泡模型未启用。", 1, MangaTranslationInstallStage.Completed));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (MangaTranslationException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException
                                   or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            throw new MangaTranslationException("本地翻译资源安装失败。请检查网络、目录权限和剩余空间后重试。");
        }
    }

    internal static async Task<bool> TryPrepareBubbleModelAsync(MangaTranslationAssetInstaller installer, string models, CancellationToken token)
    {
        try
        {
            await installer.PrepareBubbleModelAsync(models, token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is MangaTranslationException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    private string ModelReceiptPath(string modelDirectory, MangaTranslationModelOption model, MangaOcrModel recognition)
    {
        string pathKey = OperatingSystem.IsWindows() ? modelDirectory.ToUpperInvariant() : modelDirectory;
        // 固定官方版和漫画版各自的历史键，不能因为默认选择改变而覆盖另一版的回执。
        string variant = recognition == MangaOcrModel.Official ? "" : recognition.Id + "-";
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes("runtime-v2-" + variant + model.Id + "|" + pathKey));
        return Path.Combine(paths.MangaTranslationDirectory, "verified-models", Convert.ToHexString(key) + ".txt");
    }

    private bool HasModelReceipt(string models, string signature, MangaTranslationModelOption model, MangaOcrModel recognition)
    {
        string receipt = ModelReceiptPath(models, model, recognition);
        if (!IsLocalFile(receipt, Encoding.UTF8.GetByteCount(signature))) return false;
        try { return File.ReadAllText(receipt) == signature; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task WriteModelReceiptAsync(string models, string signature, CancellationToken token, MangaTranslationModelOption model)
    {
        if (MangaTranslationAssetInstaller.GetModelSignature(models, model) != signature)
            throw new MangaTranslationException("模型文件在验证后发生变化。请关闭可能占用该目录的程序，再重试下载。");

        string receipt = ModelReceiptPath(models, model, MangaOcrModel.Current);
        string directory = Path.GetDirectoryName(receipt)!;
        if (!IsLocalDirectory(directory)) throw new IOException("本地模型校验记录目录无效。");
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, signature, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (MangaTranslationAssetInstaller.GetModelSignature(models, model) != signature)
                throw new IOException("写入校验记录时模型文件已变化。");
            File.Move(temporary, receipt, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static bool HasNativeLibraries() => HasNativeLibraries(NativeDirectory);

    internal static bool HasNativeLibraries(string directory) =>
        RequiredNativeLibraries.All(name => IsLocalFile(Path.Combine(directory, name)));

    private static string? GetLegacyOverride(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return null;
        string? path = Environment.GetEnvironmentVariable(OverrideVariable);
        return string.IsNullOrWhiteSpace(path) ? null : NormalizeLocalDirectory(path,
            "本地漫画翻译后端路径需要指向本机磁盘上的实际目录。");
    }

    internal static bool IsLocalFile(string path, long? length = null)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            if (Path.GetDirectoryName(full) is not { } parent || !IsLocalDirectory(parent)) return false;
            var file = new FileInfo(full);
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
                (length is null || file.Length == length);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException) { return false; }
    }

    private static string NormalizeLocalDirectory(string path, string error)
    {
        try
        {
            // GetFullPath 可能先折叠末尾的点，必须校验原始输入。
            if (PathIdentity.HasValidDirectorySyntax(path))
            {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (IsLocalDirectoryOnDisk(full)) return full;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException) { }
        throw new MangaTranslationException(error);
    }

    internal static bool IsLocalDirectory(string path) =>
        PathIdentity.HasValidDirectorySyntax(path) && IsLocalDirectoryOnDisk(path);

    private static bool IsLocalDirectoryOnDisk(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (root is null) return false;
        if (OperatingSystem.IsWindows() &&
            (root.Length != 3 || root[1] != ':' || new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)))
            return false;

        string current = root;
        foreach (string segment in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            try
            {
                if ((File.GetAttributes(current) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return false;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        return true;
    }

    public void Dispose()
    {
        Task pending;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            pending = _install;
        }
        _lifetime.Cancel();
        try { pending.GetAwaiter().GetResult(); }
        catch (Exception) when (pending.IsFaulted || pending.IsCanceled) { }
        finally { _lifetime.Dispose(); }
    }
}
