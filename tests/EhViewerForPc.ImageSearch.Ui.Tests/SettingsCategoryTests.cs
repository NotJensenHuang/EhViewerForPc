using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Rectangle = Avalonia.Controls.Shapes.Rectangle;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EhViewerForPc.Core.Download;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Storage;
using EhViewerForPc.ViewModels;
using EhViewerForPc.Views;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class SettingsCategoryTests
{
    [AvaloniaFact]
    public async Task TextChangesCoalesceAndNavigationCommitsValidFieldsOnly()
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services);
        var settings = fixture.Services.Settings;
        editor.DefaultDownloadLabel = "中间值";
        editor.DefaultDownloadLabel = " 最后值 ";
        Assert.Empty(settings.Download.DefaultLabel);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (settings.Download.DefaultLabel.Length == 0) await Task.Delay(20, deadline.Token);
        Assert.Equal("最后值", settings.Download.DefaultLabel);

        editor.ProxyModeIndex = (int)ProxyMode.Http;
        editor.ProxyHost = "localhost";
        editor.ProxyPort = "70000";
        editor.HostsOverride = "missing-address";
        editor.ImageSearchDirectory = fixture.Folder;
        editor.SelectedCategoryIndex = 1;
        Assert.Contains("代理", editor.NetworkError);
        Assert.Contains("hosts", editor.NetworkError);
        editor.DirectEh = false;
        Assert.False(settings.Network.DirectEHAddresses);
        Assert.Empty(settings.Network.HostsOverride);
        Assert.NotEmpty(editor.IndexError);
        Assert.Equal(ProxyMode.None, settings.Network.ProxyMode);
        Assert.Empty(settings.ImageSearch.StorageDirectory);
        editor.RightToLeft = true;
        Assert.True(settings.RightToLeft);
        editor.ProxyPort = "3128";
        editor.HostsOverride = "localhost 127.0.0.1";
        editor.OnlineCacheDays = 12;
        editor.SelectedCategoryIndex = 2;
        Assert.Equal(3128, settings.Network.ProxyPort);
        Assert.Equal(ProxyMode.Http, settings.Network.ProxyMode);
        Assert.Equal(12, settings.OnlineCacheDays);
        Assert.Equal(TimeSpan.FromDays(12), fixture.Services.OnlineImages.CacheMaxAge);
        Assert.Empty(editor.NetworkError);
        editor.OnlineCacheDays = 0;
        editor.DefaultDownloadLabel = "关闭前";
        editor.Dispose();
        Assert.Equal(0, settings.OnlineCacheDays);
        Assert.Null(fixture.Services.OnlineImages.CacheMaxAge);
        Assert.Equal("关闭前", settings.Download.DefaultLabel);
        Assert.Empty(fixture.Handler.Requests);
    }

    [AvaloniaFact]
    public void InlineEditsPreserveRuntimeRowsAndLeaveDownloadRootsPending()
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services);
        var settings = fixture.Services.Settings;
        var runtimeRule = new FilterRule { Text = "运行时" };
        settings.Online.Filters.Add(runtimeRule);
        settings.Account.FavoriteSlotNames[1] = "其他分类";
        editor.FavoriteSlots[0].Name = "本机";
        editor.AddFilterCommand.Execute(null);
        var rule = Assert.Single(editor.Filters);
        rule.Text = "测试";
        editor.DownloadRoot = Path.Combine(fixture.Services.Paths.BaseDirectory, "pending");
        editor.SelectedCategoryIndex = 3;
        Assert.Equal("本机", settings.Account.FavoriteSlotNames[0]);
        Assert.Equal("其他分类", settings.Account.FavoriteSlotNames[1]);
        Assert.Equal("测试", settings.Online.Filters[1].Text);
        rule.Enabled = false;
        Assert.False(settings.Online.Filters[1].Enabled);
        editor.RemoveFilterCommand.Execute(rule);
        rule.Text = "已删除的规则";
        editor.Dispose();
        Assert.Same(runtimeRule, Assert.Single(settings.Online.Filters));
        Assert.NotEqual(editor.DownloadRoot, fixture.Services.Downloads.RootPath);
        Assert.False(Directory.Exists(editor.DownloadRoot));
    }

    [AvaloniaFact]
    public async Task SettingsPageHasNoSaveActionAndCommitsTextOnEnter()
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services) { SelectedCategoryIndex = 3 };
        var page = new SettingsPage { DataContext = editor };
        var window = new Window { Width = 540, Height = 420, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var buttons = page.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.DoesNotContain(buttons, b => b.Content is string caption && caption.Contains("保存"));
            var action = buttons.Single(b => AutomationProperties.GetAutomationId(b) == "Settings.ChangeDownloadDirectory");
            Assert.False(action.IsVisible);
            var label = page.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "默认标签");
            label.Focus();
            label.Text = "回车生效";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal("回车生效", fixture.Services.Settings.Download.DefaultLabel);
            label.Text = "失焦生效";
            page.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "下载根目录").Focus();
            Assert.Equal("失焦生效", fixture.Services.Settings.Download.DefaultLabel);
            editor.DownloadRoot = AppSettings.NormalizeRoot(fixture.Services.Downloads.RootPath + "-new");
            Assert.True(action.IsVisible);
            Assert.True(await editor.ChangeDownloadDirectoryAsync());
            Dispatcher.UIThread.RunJobs();
            Assert.False(action.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CompletedTagRequestCannotRestoreAnOlderAddress()
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services) { TagTranslationUrl = "https://example.org/tags-before.json" };
        var update = editor.UpdateTagTranslationsCommand.ExecuteAsync(null);
        try
        {
            await fixture.Handler.TagUpdateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            editor.TagTranslationUrl = "https://example.org/tags-after.json";
            editor.FlushPendingEdits();
        }
        finally { fixture.Handler.Release.TrySetResult(); }
        await update;
        Assert.Equal(1, fixture.Services.Settings.Online.TagTranslationCount);
        Assert.Equal(editor.TagTranslationUrl, fixture.Services.Settings.Online.TagTranslationUrl);
        editor.Dispose();
        fixture.Services.Dispose();
        Assert.Equal(editor.TagTranslationUrl, new SettingsStore(fixture.Services.Paths).Load(out _).Online.TagTranslationUrl);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisablingOrRemovingEffectiveDownloadRootStopsAutomaticRegistration(bool remove)
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        var services = fixture.Services;
        using var editor = new SettingsViewModel(services);
        string root = AppSettings.NormalizeRoot(services.Downloads.RootPath);
        editor.DownloadRoot = root + "-pending";
        editor.DownloadAddAsSource = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (!editor.Sources.Any(r => r.RootPath == root)) await Task.Delay(10, deadline.Token);
        Assert.False(Directory.Exists(editor.DownloadRoot));
        var row = editor.Sources.Single(r => r.RootPath == root);
        if (remove) editor.RemoveSource(row);
        else row.Enabled = false;
        Assert.False(editor.DownloadAddAsSource);
        Assert.False(services.Settings.Download.AddAsSource);
        Assert.Null(await services.EnsureDownloadSourceAsync(deadline.Token));
        editor.Dispose();
        services.Dispose();
        var restored = new SettingsStore(services.Paths).Load(out _);
        Assert.False(restored.Download.AddAsSource);
        Assert.DoesNotContain(restored.Sources, s => s.RootPath == root && s.Enabled);
        Assert.Equal(root, AppSettings.NormalizeRoot(restored.Download.RootPath));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticRegistrationRejectsAnIndexInsideTheEffectiveDownloadRoot(bool useKeyboard)
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        var services = fixture.Services;
        string root = AppSettings.NormalizeRoot(services.Downloads.RootPath);
        using var editor = new SettingsViewModel(services)
        {
            ImageSearchDirectory = Path.Combine(root, "index"),
            ImageSearchEnabled = true,
            SelectedCategoryIndex = 3,
        };
        Assert.True(services.Settings.ImageSearch.Enabled);
        var page = new SettingsPage { DataContext = editor };
        var window = new Window { Width = 920, Height = 640, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var registration = page.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Content is "注册为本地库数据源");
            Assert.False(registration.IsChecked);
            Assert.True(registration.Focus());
            if (useKeyboard)
            {
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            }
            else
            {
                registration.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var point = registration.TranslatePoint(new Point(10, registration.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.False(editor.DownloadAddAsSource);
            Assert.False(services.Settings.Download.AddAsSource);
            Assert.Contains("图片索引目录", editor.DownloadStatus);
            Assert.False(registration.IsChecked);
            Assert.DoesNotContain(services.Settings.Sources, source => source.RootPath == root);
            Assert.False(Directory.Exists(root));
            Assert.Contains("尚未建立", (await services.ImageSearch.GetStatusAsync()).Message);

            // 模拟旧版配置或在创建目录期间切换索引位置，服务层也不能注册冲突路径。
            services.Settings.Download.AddAsSource = true;
            Assert.Null(await services.EnsureDownloadSourceAsync(TestContext.Current.CancellationToken));
            Assert.False(services.Settings.Download.AddAsSource);
            Assert.DoesNotContain(services.Settings.Sources, source => source.RootPath == root);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(1, false)]
    public async Task ConflictingRootChangesDoNotRegisterOrMoveDownloads(int mode, bool automatic)
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        var services = fixture.Services;
        string root = AppSettings.NormalizeRoot(services.Downloads.RootPath);
        Directory.CreateDirectory(root);
        var source = services.Settings.AddSource(root);
        string target = root + "-target";
        string marker = Path.Combine(root, "marker.txt");
        await File.WriteAllTextAsync(marker, "原始文件", TestContext.Current.CancellationToken);
        using var editor = new SettingsViewModel(services)
        {
            ImageSearchDirectory = Path.Combine(target, "index"),
            ImageSearchEnabled = true,
            DownloadAddAsSource = automatic,
            DownloadDirectoryMode = mode,
            DownloadRoot = target,
        };
        Assert.False(await editor.ChangeDownloadDirectoryAsync());
        Assert.Contains("图片索引目录", editor.DownloadStatus);
        Assert.Equal(automatic, services.Settings.Download.AddAsSource);
        Assert.Equal(root, AppSettings.NormalizeRoot(services.Downloads.RootPath));
        Assert.Equal(root, source.RootPath);
        Assert.False(Directory.Exists(target));
        Assert.True(File.Exists(marker));
    }

    [AvaloniaFact]
    public async Task IncreasingGalleryLimitFillsAnActiveQueueWithoutRestartingOrResumingIdleTasks()
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        fixture.Handler.BlockGallery = true;
        var downloads = fixture.Services.Downloads;
        using var editor = new SettingsViewModel(fixture.Services);
        void SetLimit(int value)
        {
            editor.MaxConcurrentTasks = value;
            editor.FlushPendingEdits();
        }
        SetLimit(1);
        var first = downloads.Enqueue(new EhGalleryDetails { Gid = 42, Token = "aaaa111111", Title = "一" },
            startImmediately: false, needsGalleryDetails: true);
        SetLimit(2);
        Assert.Equal(DownloadState.Pending, first.State);
        SetLimit(1);
        var second = downloads.Enqueue(new EhGalleryDetails { Gid = 43, Token = "bbbb222222", Title = "二" },
            needsGalleryDetails: true);
        await fixture.Handler.GalleryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadState.Running, second.State);
        Assert.Equal(DownloadState.Pending, first.State);
        SetLimit(2);
        Assert.Equal(DownloadState.Running, first.State);
        SetLimit(1);
        Assert.Equal(2, downloads.ActiveCount);
        Assert.Equal(DownloadState.Running, second.State);
        var third = downloads.Enqueue(new EhGalleryDetails { Gid = 44, Token = "cccc333333", Title = "三" });
        Assert.Equal(DownloadState.Pending, third.State);
        downloads.PauseAll();
    }

    [AvaloniaTheory]
    [InlineData("bad*name")]
    [InlineData("bad?name")]
    [InlineData("bad:name")]
    [InlineData("NUL.log")]
    [InlineData("com1")]
    [InlineData("LPT3.txt")]
    [InlineData("trailing.")]
    public void NonexistentParentDoesNotHideInvalidDirectoryParts(string part)
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services);
        using var translation = new MangaTranslationSettingsViewModel(fixture.Services);
        var settings = fixture.Services.Settings;
        var saved = settings.MangaTranslationModelDirectory;
        string path = Path.Combine(fixture.Services.Paths.BaseDirectory, "missing-parent", part, "child");
        editor.ImageSearchDirectory = path;
        editor.FlushPendingEdits();
        Assert.NotEmpty(editor.IndexError);
        Assert.Empty(settings.ImageSearch.StorageDirectory);
        translation.ModelDirectory = path;
        translation.CommitDirectory();
        Assert.True(translation.HasDirectoryError);
        Assert.Equal(saved, settings.MangaTranslationModelDirectory);
    }

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\data\.cache\测试", true)]
    [InlineData(@"\\files.example.org\share\subdir", true)]
    [InlineData(@"\\files.example.org\share", true)]
    [InlineData(@"\\files.example.org\share\bad*part", false)]
    [InlineData(@"\\files.example.org", false)]
    [InlineData(@"D:relative", false)]
    public void DirectorySyntaxIsCheckedWithoutAccessingTheFilesystem(string path, bool expected) =>
        Assert.Equal(expected, PathIdentity.HasValidDirectorySyntax(path));

    [AvaloniaTheory]
    [InlineData(1200, false)]
    [InlineData(920, false)]
    [InlineData(740, false)]
    [InlineData(640, false)]
    [InlineData(540, false)]
    [InlineData(1200, true)]
    [InlineData(920, true)]
    [InlineData(740, true)]
    [InlineData(640, true)]
    [InlineData(540, true)]
    public void TabStripKeepsEveryCategoryReachableAndSynchronizesSelection(int width, bool light)
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services);
        editor.SelectedCategoryIndex = 4;
        var page = new SettingsPage { DataContext = editor };
        var window = new Window
        {
            Width = width,
            Height = width == 540 ? 420 : 600,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark,
            Content = page,
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var categories = page.FindControl<TabStrip>("SettingsCategories")!;
            Assert.IsType<WrapPanel>(categories.ItemsPanelRoot);
            Assert.Equal(editor.Categories.Length, categories.Items.Count);
            Assert.Equal(4, categories.SelectedIndex);

            for (int index = 0; index < editor.Categories.Length; index++)
            {
                var item = Assert.IsType<TabStripItem>(categories.ContainerFromIndex(index));
                Assert.Equal(editor.Categories[index], item.Content);
                Assert.Equal(13, item.FontSize);
                Assert.True(item.IsEffectivelyVisible);
                Point position = item.TranslatePoint(default, categories)!.Value;
                Assert.InRange(position.X, 0, categories.Bounds.Width - item.Bounds.Width + 0.5);
                Assert.InRange(position.Y, 0, categories.Bounds.Height - item.Bounds.Height + 0.5);

                Point center = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(index, editor.SelectedCategoryIndex);
                Assert.True(item.IsSelected);
                var indicator = item.GetVisualDescendants().OfType<Rectangle>()
                    .Single(visual => visual.Name == "PART_SelectedPipe");
                Assert.True(indicator.IsVisible);
                Assert.True(indicator.Bounds.Width > indicator.Bounds.Height);
                Point indicatorPosition = indicator.TranslatePoint(default, item)!.Value;
                Assert.InRange(item.Bounds.Height - indicatorPosition.Y - indicator.Bounds.Height, 0, 4);
            }

            editor.SelectedCategoryIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, categories.SelectedIndex);
        }
        finally { window.Close(); }
    }
}
