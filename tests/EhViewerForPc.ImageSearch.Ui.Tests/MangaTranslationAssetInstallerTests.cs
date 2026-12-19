using System.Net;
using EhViewerForPc.Core.Storage;
using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaTranslationAssetInstallerTests
{
    [Theory]
    [InlineData(null, "manga-ft-q8")]
    [InlineData("", "manga-ft-q8")]
    [InlineData("  ", "manga-ft-q8")]
    [InlineData("manga-ft-q8", "manga-ft-q8")]
    [InlineData(" MANGA-FT-Q8 ", "manga-ft-q8")]
    [InlineData("official", "official")]
    [InlineData("unknown", "official")]
    public void DefaultOcrAndExplicitOverridesArePinnedForTheWorker(string? requested, string expected)
    {
        var recognition = MangaOcrModel.Select(requested);
        Assert.Equal(expected, recognition.Id);
        var resources = new MangaTranslationBackendPaths("native", "models", MangaTranslationModelOption.Choices[0], "verified")
            { Recognition = recognition };
        var process = MangaTranslationWorker.CreateStartInfo("page.png", resources, persistent: true);
        Assert.Equal(expected, process.Environment[MangaOcrModel.EnvironmentKey]);
        Assert.NotEqual(resources with { Recognition = MangaOcrModel.Official },
            resources with { Recognition = MangaOcrModel.Manga });
    }

    [Fact]
    public void OfficialAndMangaModelsRequireSeparateMatchingWeights()
    {
        var official = MangaOcrModel.Official;
        var manga = MangaOcrModel.Manga;
        Assert.NotEqual(official.DirectoryName, manga.DirectoryName);
        Assert.True(manga.Matches(manga.DirectoryName + "/" + manga.TextFile, 498_309_152));
        Assert.True(manga.Matches(manga.DirectoryName + "/" + manga.VisionFile, 881_769_760));
        Assert.False(manga.Matches(manga.DirectoryName + "/" + manga.TextFile, official.TextBytes));
        Assert.False(manga.Matches(official.DirectoryName + "/" + official.VisionFile, official.VisionBytes));
    }

    [Fact]
    public async Task MissingResourcesCannotCreateAReceiptOrStartADownloadDuringTranslation()
    {
        using var directory = new TestDirectory();
        using var backend = new MangaTranslationBackendService(new AppPaths(directory.Path));
        var model = MangaTranslationModelOption.Choices[0];
        Assert.Null(await backend.ResolveForTranslationAsync(directory.Path, model, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            backend.ResolveForTranslationAsync(directory.Path, model, new CancellationToken(canceled: true)));
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public void TemporaryUpgradeFailureRetriesAfterThirtySecondsWhileBadHashesWaitForNewFiles()
    {
        const long started = 100_000;
        var failure = new MangaTranslationBackendService.UpgradeFailure("models", "original", started);
        Assert.True(failure.ShouldDelay("models", "original", started + 29_999));
        Assert.False(failure.ShouldDelay("models", "original", started + 30_000));
        Assert.False(failure.ShouldDelay("models", "changed", started));
        Assert.False(failure.ShouldDelay("elsewhere", "original", started));

        var badHash = failure with { TemporaryFailureAt = null };
        Assert.True(badHash.ShouldDelay("models", "original", started + 300_000));
        Assert.False(badHash.ShouldDelay("models", "replaced", started + 1));
    }

    [Fact]
    public async Task UnavailableUpgradeFilesAreNotPermanentHashFailures()
    {
        using var directory = new TestDirectory();
        await Assert.ThrowsAsync<IOException>(() =>
            MangaTranslationAssetInstaller.VerifyMangaOcrAsync(directory.Path, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MangaTranslationAssetInstaller.VerifyMangaOcrAsync(directory.Path, new CancellationToken(canceled: true)));
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public void CpuFallbackAssetsPermitSetupWithoutGpuLibraries()
    {
        using var directory = new TestDirectory();
        foreach (string runtime in new[] { "ort", "gguf" })
        {
            string root = Path.Combine(directory.Path, runtime);
            Directory.CreateDirectory(root);
            foreach (string name in new[] { "msvcp140.dll", "msvcp140_1.dll", "vcruntime140.dll", "vcruntime140_1.dll" })
                File.WriteAllBytes(Path.Combine(root, name), []);
        }

        foreach (string path in new[] { "ort/onnxruntime.dll", "ort/onnxruntime_providers_shared.dll", "gguf/llama.dll",
            "gguf/mtmd.dll", "gguf/ggml.dll", "gguf/ggml-base.dll", "gguf/ggml-cpu-x64.dll", "gguf/libomp.dll" })
            File.WriteAllBytes(Path.Combine(directory.Path, path), []);

        Assert.True(MangaTranslationBackendService.HasNativeLibraries(directory.Path));
        File.Delete(Path.Combine(directory.Path, "gguf/ggml-cpu-x64.dll"));
        Assert.False(MangaTranslationBackendService.HasNativeLibraries(directory.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportsCurrentModelAndTerminatesAStalledRequest(bool receivedOneByte)
    {
        using var directory = new TestDirectory();
        using var handler = new DownloadHandler(receivedOneByte);
        using var client = new HttpClient(handler);
        var progress = new DownloadProgress();
        using var installer = new MangaTranslationAssetInstaller(null, progress, client, TimeSpan.FromMilliseconds(200));
        CancellationToken token = TestContext.Current.CancellationToken;

        MangaTranslationException error = await Assert.ThrowsAsync<MangaTranslationException>(() =>
            installer.InstallAsync(directory.Path, token).WaitAsync(TimeSpan.FromSeconds(4), token));

        Assert.Contains("manga-det-v6.onnx", error.Message);
        Assert.Contains("数据超时", error.Message);
        Assert.Contains(progress.Updates, update => update.Stage == MangaTranslationInstallStage.Connecting &&
            update.FileName == "manga-det-v6.onnx" && update.SourceHost == "hf-mirror.com" && update.Fraction == -1);
        Assert.Equal(receivedOneByte, progress.Updates.Any(update => update.Stage == MangaTranslationInstallStage.Downloading &&
            update.FileName == "manga-det-v6.onnx" && update.BytesReceived == 1 && update.TotalBytes == 1_816_958 && update.Fraction > 0));
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task CancelDuringDownloadLeavesNoPartialModel()
    {
        using var directory = new TestDirectory();
        using var handler = new DownloadHandler(true);
        using var client = new HttpClient(handler);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var progress = new DownloadProgress(update =>
        {
            if (update.Stage == MangaTranslationInstallStage.Downloading) stop.Cancel();
        });
        using var installer = new MangaTranslationAssetInstaller(null, progress, client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            installer.InstallAsync(directory.Path, stop.Token).WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken));

        Assert.DoesNotContain(progress.Updates, update => update.Stage == MangaTranslationInstallStage.Retrying);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task UpgradeIgnoresOldOcrAndPreservesConflictingNewAsset()
    {
        using var directory = new TestDirectory();
        string oldDetector = System.IO.Path.Combine(directory.Path, "det.onnx");
        string oldRecognizer = System.IO.Path.Combine(directory.Path, "rec.onnx");
        string newDetector = System.IO.Path.Combine(directory.Path, "manga-det-v6.onnx");
        CancellationToken token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(oldDetector, "原检测权重", token);
        await File.WriteAllTextAsync(oldRecognizer, "原识别权重", token);
        await File.WriteAllTextAsync(newDetector, "手动文件", token);
        var progress = new DownloadProgress();
        using var installer = new MangaTranslationAssetInstaller(null, progress);

        Assert.Null(MangaTranslationAssetInstaller.GetModelSignature(directory.Path));
        MangaTranslationException error = await Assert.ThrowsAsync<MangaTranslationException>(() =>
            installer.InstallAsync(directory.Path, token));

        Assert.Contains("manga-det-v6.onnx", error.Message);
        Assert.DoesNotContain(progress.Updates, update => update.Stage == MangaTranslationInstallStage.Connecting);
        Assert.Equal("原检测权重", await File.ReadAllTextAsync(oldDetector, token));
        Assert.Equal("原识别权重", await File.ReadAllTextAsync(oldRecognizer, token));
        Assert.Equal("手动文件", await File.ReadAllTextAsync(newDetector, token));
    }

    [Fact]
    public async Task OptionalBubbleFailureKeepsExistingFileAndRequiredIdentity()
    {
        using var directory = new TestDirectory();
        string bubble = Path.Combine(directory.Path, "bubblepop.onnx");
        const string requiredSignature = "已有必需资源回执";
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(MangaBubbleModelStatus.Missing, MangaTranslationAssetInstaller.GetBubbleModelStatus(directory.Path));
        Assert.Equal(requiredSignature, MangaTranslationAssetInstaller.AddBubbleSignature(directory.Path, requiredSignature));
        await File.WriteAllTextAsync(bubble, "手动放入的模型", token);
        var progress = new DownloadProgress();
        using var installer = new MangaTranslationAssetInstaller(null, progress);

        Assert.False(await MangaTranslationBackendService.TryPrepareBubbleModelAsync(installer, directory.Path, token));
        Assert.Equal(MangaBubbleModelStatus.Invalid, MangaTranslationAssetInstaller.GetBubbleModelStatus(directory.Path));
        Assert.Null(MangaTranslationAssetInstaller.GetVerifiedBubbleModelPath(directory.Path));
        Assert.Equal(requiredSignature, MangaTranslationAssetInstaller.AddBubbleSignature(directory.Path, requiredSignature));
        Assert.DoesNotContain(progress.Updates, update => update.Stage == MangaTranslationInstallStage.Connecting);
        Assert.Equal("手动放入的模型", await File.ReadAllTextAsync(bubble, token));
    }

    [Fact]
    public async Task PreparingOptionalBubbleDownloadsFixedVersionAndChangesCacheIdentity()
    {
        string? fixture = Environment.GetEnvironmentVariable("EHVIEWER_BUBBLEPOP_TEST_MODEL");
        Assert.SkipUnless(File.Exists(fixture), "需要 EHVIEWER_BUBBLEPOP_TEST_MODEL 指向已校验的公开权重。");
        var token = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        using var server = new BubbleDownloadHandler(fixture!);
        using var client = new HttpClient(server);
        using var installer = new MangaTranslationAssetInstaller(null, null, client);
        const string requiredSignature = "已有必需资源回执\n";

        Assert.True(await MangaTranslationBackendService.TryPrepareBubbleModelAsync(installer, directory.Path, token));
        Assert.Equal(MangaBubbleModelStatus.Ready, MangaTranslationAssetInstaller.GetBubbleModelStatus(directory.Path));
        Assert.Equal(Path.Combine(directory.Path, "bubblepop.onnx"), MangaTranslationAssetInstaller.GetVerifiedBubbleModelPath(directory.Path));
        string installed = MangaTranslationAssetInstaller.AddBubbleSignature(directory.Path, requiredSignature);
        Assert.StartsWith(requiredSignature + "bubblepop.onnx\t3752020\t", installed);
        Assert.True(await MangaTranslationBackendService.TryPrepareBubbleModelAsync(installer, directory.Path, token));
        Assert.Equal(installed, MangaTranslationAssetInstaller.AddBubbleSignature(directory.Path, requiredSignature));
        Assert.Equal(1, server.Requests);
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Join(AppContext.BaseDirectory,
            "model-install-test-" + Guid.NewGuid().ToString("N"))).FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class DownloadProgress(Action<MangaTranslationInstallProgress>? onUpdate = null)
        : IProgress<MangaTranslationInstallProgress>
    {
        public List<MangaTranslationInstallProgress> Updates { get; } = [];

        public void Report(MangaTranslationInstallProgress update)
        {
            Updates.Add(update);
            onUpdate?.Invoke(update);
        }
    }

    private sealed class DownloadHandler(bool receivedOneByte) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!receivedOneByte) await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) };
        }
    }

    private sealed class BubbleDownloadHandler(string file) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests++;
            Assert.Equal("https://raw.githubusercontent.com/letmutex/bubble-pop/4d061822eb75994f8d9cc9c610d518654a8e4df0/web-demo/assets/model.onnx",
                request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(file)) });
        }
    }

    private sealed class StalledStream : Stream
    {
        private bool _readFirstByte;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (_readFirstByte) await Task.Delay(Timeout.Infinite, token);
            _readFirstByte = true;
            buffer.Span[0] = 0;
            return 1;
        }

        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
