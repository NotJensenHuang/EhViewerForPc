using System.Net;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;
using EhViewerForPc.Services;
using EhViewerForPc.ViewModels;
using EhViewerForPc.Views;
using SkiaSharp;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class ReaderAutoTranslationTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("Japanese", false)]
    [InlineData("Chinese / Japanese", false)]
    [InlineData("Chinese", true)]
    [InlineData("traditional chinese", true)]
    [InlineData("English", true)]
    public void OnlyConfirmedNonJapaneseLanguageDefersPreparation(string? language, bool defer) =>
        Assert.Equal(defer, ReaderViewModel.HasNonJapaneseHint(language));

    [AvaloniaFact]
    public async Task SkippedPageDelaysButDoesNotCancelTranslationOfTheNextJapanesePage()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            var first = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.False(first.Context.DeferPreparation);
            first.Completion.SetResult(new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 160, 240,
                [new("你好", "", 8, 8, 80, 72) { Review = MangaTranslationRegionReview.AlreadyChinese }]));
            await WaitForAsync(() => !page.ViewModel.IsTranslationRunning, deadline.Token);
            Assert.True(page.ViewModel.TryNavigateToPageNumber(2));
            var second = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(second.Context.DeferPreparation);
            second.Completion.SetResult(Response("日本語对白译文"));
            await WaitForAsync(() => page.ViewModel.HasImageTranslation, deadline.Token);
            Assert.True(page.ViewModel.TryNavigateToPageNumber(3));
            var third = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.False(third.Context.DeferPreparation);
            third.Completion.SetResult(Response("第三页"));
            await WaitForAsync(() => !page.ViewModel.IsTranslationRunning, deadline.Token);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ManualTranslationCanRetrySkippedTextAfterAnErrorAndKeepTheSuccessfulResult()
    {
        using var fixture = new Fixture();
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            var first = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(first.Context.Automatic);
            first.Completion.SetResult(new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 160, 240,
                [new("你好吗", "", 8, 8, 80, 72) { Review = MangaTranslationRegionReview.AlreadyChinese }]));
            await WaitForAsync(() => !page.ViewModel.IsTranslationRunning, deadline.Token);
            Assert.Contains("跳过自动翻译", page.ViewModel.TranslationText);
            Assert.Contains("可手动翻译", page.ViewModel.AutomaticTranslationStatus);
            Assert.False(page.ViewModel.IsTranslationOpen);
            Assert.DoesNotContain("待复核", page.ViewModel.TranslationText);
            Assert.Null(page.ViewModel.ActiveTranslationOverlay);
            Task manual = page.TranslateCurrentPageAsync();
            var failed = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.False(failed.Context.Automatic);
            failed.Completion.SetException(new MangaTranslationException("暂时失败"));
            await manual;
            Assert.Contains("你好吗", page.ViewModel.TranslationText);
            manual = page.TranslateCurrentPageAsync();
            var retry = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            retry.Completion.SetResult(Response("手动译文"));
            await manual;
            await page.TranslateCurrentPageAsync();
            Assert.Contains("手动译文", page.ViewModel.TranslationText);
            Assert.False(fixture.Requests.Reader.TryRead(out _));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ReadingMode.Single)]
    [InlineData(ReadingMode.Double)]
    [InlineData(ReadingMode.Continuous)]
    public async Task ToggleUsesTheVisibleDecodedPageAndKeepsTheTranslationPanelClosed(ReadingMode mode)
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = mode;
        using var page = fixture.CreateReader();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            var toggle = page.FindControl<ToggleButton>("AutoTranslationToggle")!;
            Assert.False(toggle.IsChecked);
            Assert.False(fixture.Requests.Reader.TryRead(out _));
            toggle.IsChecked = true;
            var first = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.Equal("00000001.png", Path.GetFileName(first.Image.Path));
            first.Completion.SetResult(Response("第一页译文"));
            await WaitForAsync(() => page.ViewModel.ActiveTranslationOverlay is not null, deadline.Token);
            Assert.False(page.ViewModel.IsTranslationOpen);
            Assert.Contains("第一页译文", page.ViewModel.TranslationText);
            Assert.True(page.ViewModel.ActiveTranslationOverlay!.Matches(first.Image));
            page.ViewModel.ToggleTranslationImageCommand.Execute(null);
            Assert.Null(page.ViewModel.ActiveTranslationOverlay);
            page.ViewModel.OpenTranslationTextCommand.Execute(null);
            Assert.True(page.ViewModel.IsTranslationOpen);
            page.ViewModel.CloseTranslationPanel();

            Assert.True(page.ViewModel.TryNavigateToPageNumber(2));
            var second = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.Equal("00000002.png", Path.GetFileName(second.Image.Path));
            Assert.False(page.ViewModel.IsTranslationOpen);
            toggle.IsChecked = false;
            Assert.True(second.Token.IsCancellationRequested);
            second.Completion.SetResult(Response("关闭开关后迟到的译文"));
            await WaitForAsync(() => !page.ViewModel.IsTranslationRunning, deadline.Token);
            Assert.Null(page.ViewModel.ActiveTranslationOverlay);
            Assert.Empty(page.ViewModel.TranslationText);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FastTurnsAndPreferenceChangesCancelPriorWorkWithoutPublishingLateText()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 740, Height = 600, Content = page };
        try
        {
            window.Show();
            var first = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(page.ViewModel.TryNavigateToPageNumber(2));
            Assert.True(page.ViewModel.TryNavigateToPageNumber(3));
            Assert.True(first.Token.IsCancellationRequested);
            var current = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.Equal("00000003.png", Path.GetFileName(current.Image.Path));
            first.Completion.SetResult(Response("上一页迟到"));
            Assert.Empty(page.ViewModel.TranslationText);

            fixture.Services.SaveTranslationModel(MangaTranslationModelOption.Find(MangaTranslationModelOption.HyMangaId)!);
            Assert.True(current.Token.IsCancellationRequested);
            var changed = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.Equal(current.Image, changed.Image);
            current.Completion.SetResult(Response("旧配置迟到"));
            changed.Completion.SetResult(Response("当前页译文"));
            await WaitForAsync(() => page.ViewModel.ActiveTranslationOverlay is not null, deadline.Token);
            Assert.Contains("当前页译文", page.ViewModel.TranslationText);
            Assert.DoesNotContain("迟到", page.ViewModel.TranslationText);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OnlinePageStartsAutomaticTranslationOnlyAfterTheImageIsDecoded()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateOnlineReader();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 740, Height = 600, Content = page };
        try
        {
            window.Show();
            await fixture.Online.ImageStarted.Task.WaitAsync(deadline.Token);
            await Task.Delay(500, deadline.Token);
            Assert.False(fixture.Requests.Reader.TryRead(out _));
            fixture.Online.ReleaseImage.TrySetResult();
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(File.Exists(request.Image.Path));
            Assert.True(Path.IsPathFullyQualified(request.Image.Path));
            request.Completion.SetResult(Response("在线页译文"));
            await WaitForAsync(() => page.ViewModel.ActiveTranslationOverlay is not null, deadline.Token);
            Assert.True(page.ViewModel.ActiveTranslationOverlay!.Matches(request.Image));
        }
        finally
        {
            fixture.Online.ReleaseImage.TrySetResult();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SavedTogglePersistsAndIsSharedByReaderInstances()
    {
        using var fixture = new Fixture();
        using var first = fixture.CreateReader();
        using var second = fixture.CreateReader();
        Assert.False(first.ViewModel.AutoTranslateReaderPages);
        first.ViewModel.AutoTranslateReaderPages = true;
        Assert.True(second.ViewModel.AutoTranslateReaderPages);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await WaitForAsync(() => fixture.Services.SettingsStore.Load(out _).AutoTranslateReaderPages, deadline.Token);
        second.ViewModel.AutoTranslateReaderPages = false;
        Assert.False(first.ViewModel.AutoTranslateReaderPages);
        await WaitForAsync(() => !fixture.Services.SettingsStore.Load(out _).AutoTranslateReaderPages, deadline.Token);
    }

    [AvaloniaFact]
    public async Task OcrReviewOnlyPageHasSelectableResultAndNoImageOverlay()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 740, Height = 600, Content = page };
        try
        {
            window.Show();
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            request.Completion.SetResult(new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 160, 240, [])
            {
                OcrObservations =
                [
                    new MangaOcrObservation(1, [new(5, 6), new(25, 6), new(25, 40), new(5, 40)],
                        0.90f, "ザ", MangaOcrDirection.Vertical, MangaOcrReview.Truncated),
                ],
            });

            await WaitForAsync(() => page.ViewModel.HasTranslationText, deadline.Token);
            Assert.Null(page.ViewModel.ActiveTranslationOverlay);
            Assert.False(page.ViewModel.IsTranslationOpen);
            page.ViewModel.OpenTranslationTextCommand.Execute(null);
            Assert.True(page.ViewModel.IsTranslationOpen);
            Assert.Contains("待核对 #1", page.ViewModel.TranslationText);
            Assert.Contains("识别达到长度上限", page.ViewModel.TranslationText);
            Assert.DoesNotContain("置信度", page.ViewModel.TranslationText);
            Assert.Contains("ザ", page.ViewModel.TranslationText);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SoundEffectOnlyPageShowsOriginalAndSkipWithoutReviewOrOverlay()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            request.Completion.SetResult(new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 160, 240, [])
            {
                OcrObservations =
                [
                    new MangaOcrObservation(1, [new(5, 6), new(25, 6), new(25, 40), new(5, 40)],
                        0.90f, "ガタンッ！", MangaOcrDirection.Vertical, MangaOcrReview.None)
                    { IsOutsideBubbleSoundEffect = true },
                ],
            });

            await WaitForAsync(() => page.ViewModel.HasTranslationText, deadline.Token);
            Assert.Null(page.ViewModel.ActiveTranslationOverlay);
            Assert.Contains("ガタンッ！", page.ViewModel.TranslationText);
            Assert.Contains("泡外音效，已跳过翻译", page.ViewModel.TranslationText);
            Assert.DoesNotContain("待核对", page.ViewModel.TranslationText);
            Assert.Equal("本页 1 个泡外音效已跳过翻译。", page.ViewModel.TranslationStatus);
            page.ViewModel.OpenTranslationTextCommand.Execute(null);
            Assert.True(page.ViewModel.IsTranslationOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OversizedShortSourceRemainsInBilingualTextAndProtectsTheArtwork()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            request.Completion.SetResult(new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 160, 240,
            [
                new("パン！", "是！", 6, 125, 148, 92) { SourceRegionIds = [1] },
                new("みんな、急いで", "大家快点！", 16, 82, 52, 12) { SourceRegionIds = [2] },
            ])
            {
                OcrObservations =
                [
                    new(1, [new(15, 137), new(154, 125), new(146, 217), new(6, 205)],
                        0.92f, "パン！", MangaOcrDirection.Horizontal, MangaOcrReview.None),
                    new(2, [new(16, 82), new(68, 82), new(68, 94), new(16, 94)],
                        0.93f, "みんな、急いで", MangaOcrDirection.Horizontal, MangaOcrReview.None),
                ],
            });

            await WaitForAsync(() => page.ViewModel.ActiveTranslationOverlay is not null, deadline.Token);
            Assert.Contains(new Rect(6, 125, 148, 92), page.ViewModel.ActiveTranslationOverlay!.ProtectedImageBounds);
            page.ViewModel.OpenTranslationTextCommand.Execute(null);
            Assert.Contains("パン！", page.ViewModel.TranslationText);
            Assert.Contains("是！", page.ViewModel.TranslationText);
            Assert.Contains("为避免遮挡画面，仅在双语文本显示。", page.ViewModel.TranslationText);
            Assert.Contains("大家快点！", page.ViewModel.TranslationText);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task CachedGpuFallbackCanBeRetriedAtMinimumWindowSize(string theme)
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 540, Height = 420, Content = page };
        window.RequestedThemeVariant = theme == "Light" ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        try
        {
            window.Show();
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.False(request.RetryGpu);
            var fallback = FallbackResponse();
            request.Completion.SetResult(fallback with
            {
                Regions = [.. fallback.Regions, new("你好吗", "", 8, 120, 80, 72) { Review = MangaTranslationRegionReview.AlreadyChinese }],
            });
            await WaitForAsync(() => page.ViewModel.HasTranslationGpuFallback, deadline.Token);
            Assert.Contains("复用曾切换到 CPU", page.ViewModel.AutomaticTranslationStatus);
            page.ViewModel.OpenTranslationTextCommand.Execute(null);
            var button = page.FindControl<Button>("RetryTranslationGpuButton")!;
            var details = page.FindControl<Expander>("TranslationExecutionExpander")!;
            Assert.True(button.IsVisible);
            Assert.True(button.IsEnabled);
            Assert.True(details.IsVisible);
            details.IsExpanded = true;
            Assert.Contains("复用缓存", page.ViewModel.TranslationExecutionDetails);
            Assert.Contains("PaddleOCR-VL 1.8", page.ViewModel.TranslationExecutionDetails);
            Assert.Contains("ggml CPU", page.ViewModel.TranslationExecutionDetails);
            Assert.Contains("GPU 显存不足", page.ViewModel.TranslationExecutionDetails);
            Assert.Contains("DirectML · 某款独立显卡 · 12 ms", page.ViewModel.TranslationExecutionDetails);
            Assert.Contains("Vulkan → ggml CPU · 某款独立显卡", page.ViewModel.TranslationExecutionDetails);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var retry = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(retry.RetryGpu);
            Assert.True(retry.Context.Automatic);
            Assert.Equal(request.Image, retry.Image);
            Assert.False(button.IsEnabled);
            page.ViewModel.CancelTranslationCommand.Execute(null);
            Assert.True(retry.Token.IsCancellationRequested);
            retry.Completion.SetResult(Response("取消后迟到"));
            await WaitForAsync(() => button.IsEnabled, deadline.Token);
            Assert.Contains("原有译文", page.ViewModel.TranslationText);
            Assert.DoesNotContain("迟到", page.ViewModel.TranslationText);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var confirmed = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(confirmed.RetryGpu);
            Assert.True(confirmed.Context.Automatic);
            confirmed.Completion.SetResult(Response("新译文") with
            {
                Execution = [new(MangaInferenceStage.Recognition, MangaExecutionProvider.Vulkan, "某款独立显卡", 31, null)],
            });
            await WaitForAsync(() => !page.ViewModel.IsTranslationRunning, deadline.Token);
            Assert.False(button.IsVisible);
            Assert.Contains("Vulkan · 某款独立显卡 · 31 ms", page.ViewModel.TranslationExecutionDetails);
            Assert.DoesNotContain("复用缓存", page.ViewModel.TranslationExecutionDetails);
            Assert.Contains("新译文", page.ViewModel.TranslationText);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ChangingPagesCancelsGpuRetryAndIgnoresLateExecutionDetails()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 740, Height = 600, Content = page };
        try
        {
            window.Show();
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            request.Completion.SetResult(FallbackResponse());
            await WaitForAsync(() => page.ViewModel.HasTranslationGpuFallback, deadline.Token);
            page.ViewModel.OpenTranslationTextCommand.Execute(null);
            page.FindControl<Button>("RetryTranslationGpuButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var retry = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(page.ViewModel.TryNavigateToPageNumber(2));
            Assert.True(retry.Token.IsCancellationRequested);
            var second = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.False(second.RetryGpu);
            Assert.NotEqual(retry.Image, second.Image);
            retry.Completion.SetResult(FallbackResponse());
            second.Completion.SetResult(Response("第二页"));
            await WaitForAsync(() => !page.ViewModel.IsTranslationRunning, deadline.Token);
            Assert.Empty(page.ViewModel.TranslationExecutionDetails);
            Assert.False(page.ViewModel.HasTranslationGpuFallback);
            Assert.Contains("第二页", page.ViewModel.TranslationText);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RetiredSceneModelCannotRunAContextRetry()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.MangaTranslationModelId = MangaTranslationModelOption.QwenContextId;
        using var page = fixture.CreateReader();
        Assert.False(page.ViewModel.SupportsTranslationScene);
        page.ViewModel.TranslationScene = "场景在车站";
        Assert.False(page.ViewModel.CanRetryWithTranslationScene);

        var image = new ReaderTranslationImage("page.png", 10, DateTime.UnixEpoch);
        await page.ViewModel.RetryTranslationWithSceneAsync(image);
        Assert.False(fixture.Requests.Reader.TryRead(out _));

        fixture.Services.SaveTranslationModel(MangaTranslationModelOption.Find(MangaTranslationModelOption.HyMangaId)!);
        Assert.False(page.ViewModel.SupportsTranslationScene);
    }

    private static async Task WaitForAsync(Func<bool> predicate, CancellationToken token)
    {
        while (!predicate()) await Task.Delay(10, token);
    }

    private static MangaTranslationResponse Response(string text) =>
        new(MangaTranslationResponse.CurrentSchemaVersion, 160, 240, [new("原文", text, 8, 8, 80, 72)]);

    private static MangaTranslationResponse FallbackResponse() => Response("原有译文") with
    {
        ModelId = MangaTranslationModelOption.HyMangaId,
        FromCache = true,
        Execution =
        [
            new(MangaInferenceStage.Detection, MangaExecutionProvider.DirectMl, "某款独立显卡", 12, null),
            new(MangaInferenceStage.Recognition, MangaExecutionProvider.Cpu, null, 1200, MangaGpuFailure.OutOfMemory),
            new(MangaInferenceStage.Translation, MangaExecutionProvider.Mixed, "某款独立显卡", 1600, MangaGpuFailure.ExecutionFailed),
        ],
    };

    private sealed record Request(ReaderTranslationImage Image, MangaTranslationPageContext Context, CancellationToken Token,
        bool RetryGpu, TaskCompletionSource<MangaTranslationResponse> Completion);

    private sealed class Fixture : IDisposable
    {
        private readonly string _gallery;

        public Fixture()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(root.FullName, "Directory.Packages.props")))
                root = root.Parent ?? throw new InvalidOperationException("无法定位工作区。");
            string directory = Path.Combine(root.FullName, ".qa", "reader-auto-translation-tests", Guid.NewGuid().ToString("N"));
            _gallery = Directory.CreateDirectory(Path.Combine(directory, "gallery")).FullName;
            Services = AppServices.Initialize(new AppPaths(Path.Combine(directory, "data")),
                settings => new EhClient(settings, new HttpClient(Online), new HttpClient(Online)));
            using var bitmap = new SKBitmap(160, 240);
            bitmap.Erase(SKColors.Orange);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            Online.Image = png.ToArray();
            for (int page = 1; page <= 3; page++)
                File.WriteAllBytes(Path.Combine(_gallery, $"{page:D8}.png"), Online.Image);
        }

        public AppServices Services { get; }
        public DelayedImageHandler Online { get; } = new();
        public Channel<Request> Requests { get; } = Channel.CreateUnbounded<Request>();

        public ReaderPage CreateReader(Action<GalleryInfo>? configure = null)
        {
            var gallery = new GalleryInfo
            {
                StableId = "translation-fixture", WorkId = "translation-fixture", Title = "漫画测试",
                FolderName = "gallery", FolderPath = _gallery, PageCount = 3, MaxPageNumber = 3,
            };
            configure?.Invoke(gallery);
            var source = new LocalReaderSource(Services, gallery);
            return new ReaderPage(new ReaderViewModel(Services, source, 1, TranslateAsync, static () => true));
        }

        public ReaderPage CreateOnlineReader(Action<EhGalleryDetails>? configure = null)
        {
            var details = new EhGalleryDetails { Gid = 42, Token = "0123456789", Title = "在线样本", Pages = 1 };
            configure?.Invoke(details);
            var index = OnlinePageIndex.ForClient(Services.Online, details.Gid, details.Token, details.Pages);
            var source = new OnlineReaderSource(Services, details, index);
            return new ReaderPage(new ReaderViewModel(Services, source, 1, TranslateAsync, static () => true));
        }

        private Task<MangaTranslationResponse> TranslateAsync(ReaderTranslationImage image, MangaTranslationPageContext context,
            CancellationToken token, bool retryGpu)
        {
            var completion = new TaskCompletionSource<MangaTranslationResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Requests.Writer.TryWrite(new Request(image, context, token, retryGpu, completion))) throw new InvalidOperationException();
            return completion.Task;
        }

        public void Dispose() => Services.Dispose();
    }

    private sealed class DelayedImageHandler : HttpMessageHandler
    {
        public byte[] Image { get; set; } = [];
        public TaskCompletionSource ImageStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseImage { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Uri uri = request.RequestUri!;
            if (uri.Host == "images.example")
            {
                ImageStarted.TrySetResult();
                await ReleaseImage.Task.WaitAsync(token);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) };
            }

            string html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                ? "<img id='img' src='https://images.example/1.png'>"
                : "<div id='gdt'><a href='https://e-hentai.org/s/1111111111/42-1'><img></a></div>";
            return new(HttpStatusCode.OK) { Content = new StringContent(html) };
        }
    }
}
