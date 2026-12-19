using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Storage;
using EhViewerForPc.Services;
using EhViewerForPc.ViewModels;
using EhViewerForPc.Views;
using Xunit;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaTranslationSettingsTests
{
    private static readonly string LayoutRoot = Path.Combine(Path.GetPathRoot(AppContext.BaseDirectory)!, "translation-layout");

    [Theory]
    [InlineData("Models")]
    [InlineData("ComicsModels")]
    public void ModelDirectoryCanShareTheSameDiskAndParent(string name)
    {
        MangaTranslationSettingsViewModel.EnsureOutsideLibrary(Path.Combine(LayoutRoot, name),
            [Path.Combine(LayoutRoot, "Comics"), Path.Combine(LayoutRoot, "Downloads")]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Comics")]
    [InlineData("Comics/models")]
    [InlineData("Downloads/models")]
    public void ModelDirectoryMustBeSeparateFromLibraryAndDownloads(string name)
    {
        Assert.Throws<MangaTranslationException>(() => MangaTranslationSettingsViewModel.EnsureOutsideLibrary(
            Path.Combine(LayoutRoot, name), [Path.Combine(LayoutRoot, "Comics"), Path.Combine(LayoutRoot, "Downloads")]));
    }

    [AvaloniaTheory]
    [InlineData("hy-mt2-7b")]
    [InlineData("qwen3-4b-context")]
    [InlineData("qwen2.5-7b-ja2zh")]
    public async Task RetiredModelStaysInSettingsButCannotBeSelectedOrInstalled(string retiredModel)
    {
        using var fixture = new SettingsFixture();
        fixture.Services.Settings.MangaTranslationModelId = retiredModel;
        using var viewModel = new MangaTranslationSettingsViewModel(fixture.Services);
        Assert.Null(viewModel.SelectedModel);
        Assert.Equal([MangaTranslationModelOption.JMangaId, MangaTranslationModelOption.HyMangaId],
            viewModel.Models.Select(model => model.Id).ToArray());
        Assert.False(viewModel.CanInstall);
        await viewModel.CheckResourcesAsync();
        Assert.Contains("选择", viewModel.OperationStatus);
        Assert.False(Directory.Exists(viewModel.ModelDirectory));
        await viewModel.InstallCommand.ExecuteAsync(null);
        Assert.False(Directory.Exists(viewModel.ModelDirectory));
        var unavailable = await Assert.ThrowsAsync<MangaTranslationException>(() =>
            fixture.Services.MangaTranslation.TranslateAsync(default, TestContext.Current.CancellationToken));
        Assert.True(unavailable.RequiresSetup);
        Assert.Equal(MangaTranslationBackendService.NoTranslationModelMessage, unavailable.Message);
        Assert.Equal(retiredModel, fixture.Services.Settings.MangaTranslationModelId);
    }

    [AvaloniaFact]
    public async Task SelectingCpuModelExposesItsLicenseAndDoesNotPrepareAutomatically()
    {
        using var fixture = new SettingsFixture(writeLegacyLanguage: true);
        using var viewModel = new MangaTranslationSettingsViewModel(fixture.Services);
        viewModel.SelectedModel = viewModel.Models.Single(model => model.Id == MangaTranslationModelOption.JMangaId);
        Assert.True(viewModel.RequiresNonCommercialLicense);
        Assert.Contains("同意许可", viewModel.InstallLabel);
        Assert.Equal(MangaTranslationModelOption.JMangaId, fixture.Services.Settings.MangaTranslationModelId);
        await viewModel.CheckResourcesAsync();
        Assert.False(Directory.Exists(viewModel.ModelDirectory));
        var error = await Assert.ThrowsAsync<MangaTranslationException>(() =>
            fixture.Services.MangaTranslation.TranslateAsync(default, TestContext.Current.CancellationToken));
        Assert.True(error.RequiresSetup);
        Assert.DoesNotContain("目标语言", error.Message);
    }

    [AvaloniaFact]
    public async Task ModelDirectoryCommitsOnFocusLossAndRejectsOverlappingPaths()
    {
        using var fixture = new SettingsFixture();
        using var editor = new MangaTranslationSettingsViewModel(fixture.Services);
        using var page = new MangaTranslationSettingsPage(editor);
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var input = page.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetAutomationId(box) == "MangaTranslation.ModelDirectory");
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(), b => b.Content is "保存位置");
            var settings = fixture.Services.Settings;
            var original = settings.MangaTranslationModelDirectory;
            string target = original + "-new";
            input.Focus();
            input.Text = target;
            Assert.Equal(original, settings.MangaTranslationModelDirectory);
            page.GetVisualDescendants().OfType<ComboBox>().Single().Focus();
            Assert.Equal(target, settings.MangaTranslationModelDirectory);
            Assert.False(Directory.Exists(target));

            editor.ModelDirectory = fixture.Services.Downloads.RootPath;
            editor.CommitDirectory();
            Assert.True(editor.HasDirectoryError);
            Assert.Equal(target, settings.MangaTranslationModelDirectory);
            await editor.RestoreDefaultDirectoryCommand.ExecuteAsync(null);
            Assert.False(editor.HasDirectoryError);
            Assert.Equal("", settings.MangaTranslationModelDirectory);
            editor.ModelDirectory = target;
            editor.Dispose();
            Assert.Equal(target, settings.MangaTranslationModelDirectory);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void SettingsPageShowsOnlyTheModelPicker()
    {
        using var fixture = new SettingsFixture(writeLegacyLanguage: true);
        using var viewModel = new MangaTranslationSettingsViewModel(fixture.Services);
        using var page = new MangaTranslationSettingsPage(viewModel);
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var picker = Assert.Single(page.GetVisualDescendants().OfType<ComboBox>());
            Assert.Equal("MangaTranslation.Model", AutomationProperties.GetAutomationId(picker));
            Assert.Equal([MangaTranslationModelOption.JMangaId, MangaTranslationModelOption.HyMangaId],
                picker.Items.Cast<MangaTranslationModelOption>().Select(model => model.Id).ToArray());
            Assert.Null(picker.SelectedItem);
            Assert.Contains(page.GetVisualDescendants().OfType<SelectableTextBlock>(),
                text => text.Text?.Contains("共用 PaddleOCR-VL 1.8", StringComparison.Ordinal) == true);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SettingsShowWhetherTheOptionalBubbleFilterCanRun()
    {
        using var fixture = new SettingsFixture();
        using var viewModel = new MangaTranslationSettingsViewModel(fixture.Services);
        using var page = new MangaTranslationSettingsPage(viewModel);
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            await viewModel.CheckResourcesAsync();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            while (viewModel.IsBusy) await Task.Delay(10, deadline.Token);
            var status = Assert.Single(page.GetVisualDescendants().OfType<SelectableTextBlock>(),
                text => AutomationProperties.GetAutomationId(text) == "MangaTranslation.BubbleModelStatus");
            Assert.Contains("未启用", status.Text);
            Assert.Contains("3.75 MB", status.Text);
            Assert.False(Directory.Exists(viewModel.ModelDirectory));

            Directory.CreateDirectory(viewModel.ModelDirectory);
            string model = Path.Combine(viewModel.ModelDirectory, "bubblepop.onnx");
            await File.WriteAllTextAsync(model, "手动文件", TestContext.Current.CancellationToken);
            await viewModel.CheckResourcesAsync();
            Assert.Contains("未通过校验", status.Text);
            Assert.Equal("手动文件", await File.ReadAllTextAsync(model, TestContext.Current.CancellationToken));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ReportsTheCurrentDownloadAndWaitsForAsyncCancellationBeforeEnablingRetry()
    {
        using var fixture = new SettingsFixture();
        using var finishCancellation = new ManualResetEventSlim();
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progressShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var viewModel = new MangaTranslationSettingsViewModel(fixture.Services, async (_, reporter, token) =>
        {
            using var registration = token.Register(() =>
            {
                cancelStarted.TrySetResult();
                finishCancellation.Wait(TimeSpan.FromSeconds(4));
            });
            reporter.Report(new MangaTranslationInstallProgress("正在下载 PaddleOCR-VL-1.8-GGUF.gguf（1 MB / 936 MB）", .25,
                MangaTranslationInstallStage.Downloading, "paddleocr-vl-1.8/PaddleOCR-VL-1.8-GGUF.gguf", 1_000_000, 935_768_736));
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        }, TestModel);
        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(viewModel.OperationStatus) && viewModel.OperationStatus.Contains("PaddleOCR-VL-1.8-GGUF.gguf"))
                progressShown.TrySetResult();
        };

        Task installing = viewModel.InstallCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsProgressIndeterminate);
        Assert.True(viewModel.CanCancel);
        await progressShown.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(.25, viewModel.Progress);
        Assert.Contains("1 MB / 936 MB", viewModel.OperationStatus);

        try
        {
            viewModel.CancelInstallCommand.Execute(null);
            await cancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.False(installing.IsCompleted);
            Assert.False(viewModel.CanInstall);
            Assert.False(viewModel.CanCancel);
            Assert.Contains("正在取消", viewModel.OperationStatus);
        }
        finally { finishCancellation.Set(); }
        await installing.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.True(viewModel.CanInstall);
        Assert.Equal("重试准备模型", viewModel.InstallLabel);
        Assert.Contains("已校验完整的模型会保留", viewModel.OperationStatus);
    }

    [AvaloniaFact]
    public async Task DownloadFailureShowsTheReasonAndAllowsRetry()
    {
        using var fixture = new SettingsFixture();
        using var viewModel = new MangaTranslationSettingsViewModel(fixture.Services, static (_, _, _) =>
            Task.FromException(new MangaTranslationException("下载 manga-det-v6.onnx 时连接超时，请重试。")), TestModel);

        await viewModel.InstallCommand.ExecuteAsync(null);

        Assert.True(viewModel.CanInstall);
        Assert.False(viewModel.CanCancel);
        Assert.Equal("重试准备模型", viewModel.InstallLabel);
        Assert.Contains("manga-det-v6.onnx", viewModel.OperationStatus);
    }

    [AvaloniaFact]
    public async Task ExistingOcrFilesStillAllowPreparingTheSelectedModel()
    {
        using var fixture = new SettingsFixture();
        var model = MangaTranslationModelOption.Choices.Single(option => option.Id == MangaTranslationModelOption.HyMangaId);
        fixture.Services.SaveTranslationModel(model);
        string directory = fixture.Services.Settings.MangaTranslationModelDirectory!;
        Directory.CreateDirectory(directory);
        string oldRecognizer = Path.Combine(directory, "rec.onnx");
        File.WriteAllText(oldRecognizer, "旧识别权重");
        string? openedDirectory = null;
        using var viewModel = new MangaTranslationSettingsViewModel(fixture.Services, (configured, _, _) =>
        {
            openedDirectory = configured;
            return Task.CompletedTask;
        }, model);

        Assert.True(viewModel.CanInstall);
        Assert.Equal("下载并准备模型", viewModel.InstallLabel);
        await viewModel.InstallCommand.ExecuteAsync(null);

        Assert.Equal(directory, openedDirectory);
        Assert.Equal(model, viewModel.SelectedModel);
        Assert.Equal("旧识别权重", File.ReadAllText(oldRecognizer));
    }

    private static MangaTranslationModelOption TestModel { get; } = new("test-model", "Test model", "test.gguf", 1);

    private sealed class SettingsFixture : IDisposable
    {
        private readonly string _root;
        public AppServices Services { get; }

        public SettingsFixture(bool writeLegacyLanguage = false)
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current is not null && !File.Exists(Path.Combine(current.FullName, "EhViewerForPc.slnx")))
                current = current.Parent;
            _root = Path.Combine(current?.FullName ?? Path.GetTempPath(), ".qa", "manga-settings-" + Guid.NewGuid().ToString("N"));
            var paths = new AppPaths(Path.Combine(_root, "data"));
            paths.EnsureCreated();
            var settings = new AppSettings();
            settings.Download.RootPath = Path.Combine(_root, "downloads");
            settings.Download.AutoStart = false;
            settings.Download.AddAsSource = false;
            settings.MangaTranslationModelDirectory = Path.Combine(_root, "models");
            Assert.True(new SettingsStore(paths).Save(settings, out _));
            if (writeLegacyLanguage)
            {
                string json = File.ReadAllText(paths.SettingsFile);
                File.WriteAllText(paths.SettingsFile, json.Insert(json.IndexOf('{') + 1, "\"mangaTranslationTargetLanguage\":\"en\","));
            }
            Services = AppServices.Initialize(paths);
        }

        public void Dispose()
        {
            Services.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }
}
