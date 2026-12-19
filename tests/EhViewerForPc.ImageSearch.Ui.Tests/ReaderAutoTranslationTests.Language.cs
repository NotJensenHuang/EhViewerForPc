using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Services;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class ReaderAutoTranslationTests
{
    [Theory]
    [InlineData("Chinese TR", "translated", "Chinese")]
    [InlineData("Traditional Chinese", "chinese", "Chinese")]
    [InlineData("简体中文", "繁體中文", "Chinese")]
    [InlineData("", "simplified chinese", "Chinese")]
    [InlineData("Japanese", "translated", "Japanese")]
    [InlineData("Japanese", "chinese", null)]
    [InlineData("Chinese", "japanese", null)]
    [InlineData("Chinese / Japanese", "chinese", null)]
    [InlineData("Chinese", "multi-language", null)]
    [InlineData("Chinese", "unknown", null)]
    [InlineData("", "translated", null)]
    public void OnlineLanguageRequiresConsistentEvidence(string language, string tag, string? expected)
    {
        var details = new EhGalleryDetails { Language = language };
        details.Tags.Add(new EhTag { Namespace = "Language", Name = tag });
        details.Tags.Add(new EhTag { Namespace = "artist", Name = "chinese" });
        Assert.Equal(expected, ReaderLanguage.ForOnline(details));
    }

    [Theory]
    [InlineData("Chinese", "[Japanese][Chinese]", "", null)]
    [InlineData("Chinese", "[中日双语]", "", null)]
    [InlineData("Chinese", "", "作品 [日文原版]", null)]
    [InlineData("Chinese", "", "日本語の題名", "Chinese")]
    [InlineData("", "[Chinese]", "", "Chinese")]
    [InlineData("", "中文是我的爱好", "", null)]
    public void ExplicitOnlineTitleMarkersCanConfirmOrContradictTheLanguage(
        string language, string title, string japaneseTitle, string? expected)
    {
        var details = new EhGalleryDetails { Language = language, Title = title, JapaneseTitle = japaneseTitle };
        Assert.Equal(expected, ReaderLanguage.ForOnline(details));
    }

    [AvaloniaFact]
    public void LocalMarkersUseWholeLabelsAndKeepMixedBooksEligible()
    {
        using var fixture = new Fixture();
        foreach (var (title, expected) in new (string Title, string? Language)[]
        {
            ("[Chinese] [Translated]", "Chinese"),
            ("[Traditional Chinese] [Chinese]", "Chinese"),
            ("[中文]", "Chinese"),
            ("【繁體中文】", "Chinese"),
            ("[汉化版]", "Chinese"),
            ("未汉化", null),
            ("不得汉化的样例 [Digital]", null),
            ("[中文][Japanese]", null),
            ("[Chinese][Japanese]", null),
            ("[Chinese][中日双语]", null),
            ("[Chinese][中文+日文]", null),
            ("[Chinese][Japanese / Chinese]", null),
            ("[Chinese][生肉]", null),
            ("[日文原版][中文]", null),
            ("[Chinese][某汉化组]", "Chinese"),
            ("[中文][某汉化组]", "Chinese"),
            ("[Chinese + Translated]", "Chinese"),
            ("[Chinese][作者甲+作者乙]", "Chinese"),
            ("[某汉化组]", null),
            ("[Japanese][Translated]", "Japanese"),
            ("[Translated]", null),
        })
        {
            using var page = fixture.CreateReader(gallery =>
            {
                gallery.Title = gallery.FolderName = title;
                (gallery.Languages, gallery.Tags) = GalleryTags.Parse(title);
            });
            Assert.Equal(expected, page.ViewModel.Source.LanguageHint);
        }

        using var download = fixture.CreateReader(gallery => gallery.Title = "[Chinese] 漫画");
        Assert.Equal("Chinese", download.ViewModel.Source.LanguageHint);
    }

    [AvaloniaFact]
    public async Task ImportedLanguageTagsNeverSuppressNavigationOrBindToAnUnverifiedCopy()
    {
        using var fixture = new Fixture();
        var services = fixture.Services;
        services.Works.FillMissingTags(new Dictionary<long, string[]> { [42] = ["language:chinese"] });
        using var online = fixture.CreateOnlineReader();
        services.Progress.RecordVisit("42");
        using var shell = new ShellViewModel(services);
        shell.History.Reload();
        var entry = Assert.Single(shell.History.Items);
        Assert.True(entry.CanOpen);
        Assert.Equal("0123456789", entry.Work.Token);
        Assert.True(entry.Work.Metadata!.LanguageUnverified);
        var backup = await services.CaptureBackupAsync(TestContext.Current.CancellationToken);
        Assert.Equal("0123456789", Assert.Single(backup.History).Gallery.Token);
        Assert.Equal("language:chinese", Assert.Single(backup.Tags[42]));
        Assert.Null(online.ViewModel.Source.LanguageHint);
    }

    [AvaloniaFact]
    public void ImportingHistoryRetainsUnboundLanguageForDisplayButNotForAutomaticSuppression()
    {
        using var fixture = new Fixture();
        fixture.Services.Works.Upsert(new WorkRecord
        {
            WorkId = "42", Gid = 42, Metadata = new GalleryMetadata { Language = "Chinese", Tags = ["language:chinese"] },
        });
        var backup = new MobileBackup();
        backup.History.Add(new MobileGallery(new EhGallerySummary
        {
            Gid = 42, Token = "0123456789", Title = "备份样例",
        }, 1000));
        fixture.Services.MergeBackupProgress(backup);
        var work = Assert.IsType<WorkRecord>(fixture.Services.Works.Get("42"));
        Assert.Equal("0123456789", work.Token);
        Assert.Equal("Chinese", work.Metadata?.Language);
        Assert.Equal("language:chinese", Assert.Single(work.Metadata!.Tags));
        Assert.True(work.Metadata.LanguageUnverified);
    }

    [AvaloniaFact]
    public void WorkMetadataOnlyAppliesToAnIdentifiedMatchingCopy()
    {
        using var fixture = new Fixture();
        const string token = "0123456789";
        fixture.Services.SaveReaderAutoTranslation(true);
        fixture.Services.Works.Upsert(new WorkRecord
        {
            WorkId = "42", Gid = 42, Token = token,
            Metadata = new GalleryMetadata { Tags = ["language:chinese", "language:translated"] },
        });
        static void Identify(GalleryInfo gallery) => (gallery.WorkId, gallery.Gid, gallery.Token) = ("42", 42, token);
        using var known = fixture.CreateReader(Identify);
        Assert.False(known.ViewModel.CanScheduleAutoTranslation);
        using var mixed = fixture.CreateReader(gallery => { Identify(gallery); gallery.Languages = ["Japanese"]; });
        Assert.True(mixed.ViewModel.CanScheduleAutoTranslation);
        using var duplicate = fixture.CreateReader(gallery => { Identify(gallery); gallery.IsDuplicateGid = true; });
        Assert.True(duplicate.ViewModel.CanScheduleAutoTranslation);
        using var conflict = fixture.CreateReader(gallery => { Identify(gallery); gallery.HasGidConflict = true; });
        Assert.True(conflict.ViewModel.CanScheduleAutoTranslation);
        static void WithoutToken(GalleryInfo gallery)
        {
            Identify(gallery);
            gallery.SourceId = "second";
            gallery.HeaderGid = gallery.Gid;
            gallery.Token = "";
        }
        using var unverified = fixture.CreateReader(WithoutToken);
        Assert.True(unverified.ViewModel.CanScheduleAutoTranslation);
        using var labeled = fixture.CreateReader(gallery => { WithoutToken(gallery); gallery.Languages = ["Chinese"]; });
        Assert.False(labeled.ViewModel.CanScheduleAutoTranslation);
        for (int i = 0; i < 2; i++)
        {
            using var other = fixture.CreateReader(gallery =>
            {
                Identify(gallery);
                gallery.SourceId = "second";
                gallery.Token = "bbbbbbbbbb";
            });
            Assert.True(other.ViewModel.CanScheduleAutoTranslation);
            Assert.Equal("bbbbbbbbbb", fixture.Services.Works.Get("42")?.Token);
            Assert.True(fixture.Services.Works.Get("42")!.Metadata!.LanguageUnverified);
        }
        using var original = fixture.CreateReader(gallery => { Identify(gallery); gallery.SourceId = "first"; });
        Assert.True(original.ViewModel.CanScheduleAutoTranslation);
        fixture.Services.Works.Upsert(WorkRecord.FromDetails(new EhGalleryDetails
        {
            Gid = 42, Token = token, Language = "Chinese",
        }));
        using var refreshed = fixture.CreateReader(Identify);
        Assert.False(refreshed.ViewModel.CanScheduleAutoTranslation);
    }

    [AvaloniaFact]
    public async Task ChineseBookSkipsBeforeSchedulingAndStillAllowsManualAndGpuRetry()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader(gallery => gallery.Languages = ["Chinese"]);
        var vm = page.ViewModel;
        var image = new ReaderTranslationImage("page.png", 10, DateTime.UnixEpoch);
        Assert.True(vm.AutoTranslateReaderPages);
        Assert.False(vm.CanScheduleAutoTranslation);
        Assert.Contains("中文", vm.AutomaticTranslationStatus);
        Assert.True(vm.CanTranslateCurrentPage);
        await vm.TranslatePageAutomaticallyAsync(image, () => throw new InvalidOperationException());
        Assert.False(fixture.Requests.Reader.TryRead(out _));
        Assert.False(vm.HasTranslationResult);
        Assert.False(vm.IsTranslationOpen);

        Task manual = vm.TranslateCurrentPageAsync(image);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var first = await fixture.Requests.Reader.ReadAsync(deadline.Token);
        Assert.False(first.Context.Automatic);
        vm.AutoTranslateReaderPages = false;
        Assert.Empty(vm.AutomaticTranslationStatus);
        Assert.False(first.Token.IsCancellationRequested);
        vm.AutoTranslateReaderPages = true;
        first.Completion.SetResult(FallbackResponse());
        await manual;
        Assert.True(vm.HasTranslationGpuFallback);
        Task retry = vm.RetryTranslationGpuAsync(() => image);
        var second = await fixture.Requests.Reader.ReadAsync(deadline.Token);
        Assert.True(second.RetryGpu);
        Assert.False(second.Context.Automatic);
        second.Completion.SetResult(Response("手动译文"));
        await retry;
        Assert.True(vm.HasImageTranslation);
        Assert.True(vm.TryNavigateToPageNumber(2));
        Assert.Null(vm.ActiveTranslationOverlay);
        Assert.False(vm.CanScheduleAutoTranslation);
        Assert.False(fixture.Requests.Reader.TryRead(out _));
    }

    [AvaloniaFact]
    public async Task OpeningChineseThenJapaneseOnlySchedulesTheJapaneseBook()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var chinese = fixture.CreateOnlineReader(details =>
        {
            details.Tags.Add(new EhTag { Namespace = "language", Name = "translated" });
            details.Tags.Add(new EhTag { Namespace = "language", Name = "chinese" });
        });
        using var japanese = fixture.CreateReader(gallery => gallery.Languages = ["Japanese"]);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window { Width = 540, Height = 420, Content = chinese };
        try
        {
            window.Show();
            Assert.False(chinese.ViewModel.CanScheduleAutoTranslation);
            await fixture.Online.ImageStarted.Task.WaitAsync(deadline.Token);
            fixture.Online.ReleaseImage.TrySetResult();
            await Task.Delay(600, deadline.Token);
            Assert.False(fixture.Requests.Reader.TryRead(out _));
            window.Content = japanese;
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            Assert.True(request.Context.Automatic);
            Assert.False(request.Context.DeferPreparation);
            Assert.Equal("00000001.png", Path.GetFileName(request.Image.Path));
            window.Content = chinese;
            Assert.True(request.Token.IsCancellationRequested);
            request.Completion.SetResult(Response("迟到的日文译文"));
            Assert.False(chinese.ViewModel.HasTranslationResult);
            Assert.False(chinese.ViewModel.CanScheduleAutoTranslation);
        }
        finally { window.Close(); }
    }
}
