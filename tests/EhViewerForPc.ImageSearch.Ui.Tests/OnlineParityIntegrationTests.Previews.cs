using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EhViewerForPc.Controls;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Services;
using EhViewerForPc.ViewModels;
using EhViewerForPc.Views;
using FluentAvalonia.UI.Controls;
using SkiaSharp;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    private const string DetailFixture = """
        <h1 id="gn">[Group] Example</h1>
        <div id="gdc"><div class="cs">Manga</div></div>
        <div id="gdn"><a>Alice</a></div>
        <div id="gdd"><table><tr><td>Length:</td><td>6 pages</td></tr>
        <tr><td>Parent:</td><td><a href="/g/2/def/">Original</a></td></tr></table></div>
        <div id="gnd"><a href="/g/3/abc/">New version</a></div>
        <p class="gpc">Showing 1 - 3 of 6 images</p>
        <div id="gdt">
          <a href="/s/0123456789/1-1"><div style="width:64px;height:96px;background:transparent url(https://example.org/sheet.png) 0 0 no-repeat"></div></a>
          <a href="/s/0123456788/1-3"><div style="width:64px;height:96px;background:transparent url(https://example.org/sheet.png) -64px 0 no-repeat"></div></a>
        </div>
        """;

    private const string LastPreviewFixture = """
        <p class="gpc">Showing 4 - 6 of 6 images</p>
        <div id="gdt"><a href="/s/1234567890/1-4">4</a><a href="/s/1234567892/1-6">6</a></div>
        """;

    private sealed class PreviewTransport : HttpMessageHandler
    {
        internal ConcurrentQueue<Uri> Requests { get; } = [];
        internal ConcurrentQueue<string> Posts { get; } = [];
        internal bool FailGroup { get; set; }
        internal TaskCompletionSource? HoldGroup { get; set; }
        internal string RatingResponse { get; set; } = """{"rating_avg":4.25,"rating_cnt":25}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri);
            if (request.Method == HttpMethod.Post)
            {
                Posts.Enqueue(request.Content is MultipartFormDataContent ? "upload" : await request.Content!.ReadAsStringAsync(token));
                return new(HttpStatusCode.OK) { Content = new StringContent(uri.AbsolutePath == "/api.php" ? RatingResponse : "<html></html>") };
            }
            if (uri.AbsolutePath == "/sheet.png")
            {
                using var sheet = new SKBitmap(128, 96);
                sheet.Erase(SKColors.Red);
                sheet.Erase(SKColors.Green, new SKRectI(64, 0, 128, 96));
                using var png = sheet.Encode(SKEncodedImageFormat.Png, 100);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(png.ToArray()) };
            }
            bool next = uri.Query.Contains("p=1");
            if (next && HoldGroup is { } hold) await hold.Task;
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(next ? FailGroup ? "<html></html>" : LastPreviewFixture : DetailFixture),
            };
        }
    }

    private static Fixture WithPreviews(PreviewTransport handler) =>
        new(settings => new EhClient(settings, new HttpClient(handler, false), new HttpClient(handler, false)));

    private static OnlineGalleryViewModel PreviewGallery(Fixture fixture, ShellViewModel shell)
    {
        var vm = new OnlineGalleryViewModel(fixture.Services, shell, new() { Gid = 1, Token = "abc", Site = EhSite.ExHentai });
        var details = EhParser.ParseGalleryDetail(DetailFixture, EhSite.ExHentai, 1, "abc");
        details.ThumbUrl = "https://example.org/sheet.png";
        details.ApiUid = 42;
        details.ApiKey = "mock";
        vm.ApplyDetails(details);
        return vm;
    }

    [AvaloniaFact]
    public async Task SharedSpriteHasTwoIndependentCropsAndOneDownload()
    {
        using var transport = new PreviewTransport();
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = PreviewGallery(fixture, shell);
        Assert.Empty(vm.PreviewItems);
        await vm.TogglePreviewsCommand.ExecuteAsync(null);
        Assert.Equal([1, 3], vm.PreviewItems.Select(i => i.Number));
        Assert.Empty(transport.Requests);
        var tasks = vm.PreviewItems.Select(p => p.Thumbnail!.LoadAsync(60, 80, CancellationToken.None)).ToArray();
        var images = await Task.WhenAll(tasks);
        using var left = images[0]!;
        using var right = images[1]!;
        Assert.Equal((64, 96), (left.DecodedWidth, left.DecodedHeight));
        Assert.NotSame(left.Bitmap, right.Bitmap);
        Assert.Equal(0xffff0000u, Color(left));
        Assert.Equal(0xff008000u, Color(right));
        Assert.Equal("/sheet.png", Assert.Single(transport.Requests).AbsolutePath);
        var sheet = new PreviewSheet(vm.CoverRequest!);
        var outside = sheet.Slice(new() { Page = 1, Gid = 1, Hash = "abc", Width = 64, Height = 96, ThumbX = 65 });
        await Assert.ThrowsAsync<InvalidDataException>(() => outside.LoadAsync(0, 0, CancellationToken.None));

        static uint Color(DecodedImage image)
        {
            using var pixels = Assert.IsType<WriteableBitmap>(image.Bitmap).Lock();
            return unchecked((uint)Marshal.ReadInt32(pixels.Address));
        }
    }

    [AvaloniaFact]
    public async Task FailedAndCancelledPreviewChangesPreservePagesAndRespectOrigin()
    {
        using var transport = new PreviewTransport { FailGroup = true };
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = PreviewGallery(fixture, shell);
        await vm.TogglePreviewsCommand.ExecuteAsync(null);
        vm.PreviewInput = "3";
        await vm.JumpPreviewCommand.ExecuteAsync(null);
        Assert.True(vm.HasPreviewStatus);
        Assert.Empty(transport.Requests);
        await vm.NextPreviewCommand.ExecuteAsync(null);
        Assert.True(vm.CanRetryPreview);
        Assert.Equal(3, vm.PreviewItems[^1].Number);
        transport.FailGroup = false;
        await vm.RetryPreviewCommand.ExecuteAsync(null);
        Assert.Equal(6, vm.PreviewItems[^1].Number);
        Assert.False(vm.CanNextPreview);
        await vm.PreviousPreviewCommand.ExecuteAsync(null);
        Assert.Equal(2, transport.Requests.Count);
        Assert.All(transport.Requests, url => Assert.Equal("exhentai.org", url.Host));
        transport.HoldGroup = new();
        var pending = vm.NextPreviewCommand.ExecuteAsync(null);
        Assert.True(vm.LoadingPreview);
        await vm.TogglePreviewsCommand.ExecuteAsync(null);
        await vm.TogglePreviewsCommand.ExecuteAsync(null);
        transport.HoldGroup.SetResult();
        await pending;
        Assert.False(vm.LoadingPreview);
        Assert.Equal(3, vm.PreviewItems[^1].Number);
        Assert.False(vm.HasPreviewStatus);
    }

    [AvaloniaFact]
    public async Task PreviewNavigatesToOriginalPageAndRestoresSelectedGroup()
    {
        using var transport = new PreviewTransport();
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        var window = new MainWindow(shell) { Width = 740, Height = 600 };
        try
        {
            window.Show();
            shell.OpenGallery(new() { Gid = 1, Token = "abc", Site = EhSite.ExHentai });
            Dispatcher.UIThread.RunJobs();
            var page = Assert.IsType<OnlineGalleryPage>(window.NavigationFrame.Content);
            var vm = Assert.IsType<OnlineGalleryViewModel>(page.DataContext);
            for (int i = 0; i < 100 && vm.Details == null; i++) await Task.Delay(10);
            await vm.TogglePreviewsCommand.ExecuteAsync(null);
            vm.PreviewInput = "2";
            await vm.JumpPreviewCommand.ExecuteAsync(null);
            vm.PreviewItems[^1].ReadCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(6, window.ActiveReader?.ViewModel.CurrentPageNumber);
            window.ActiveReader!.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(page, window.NavigationFrame.Content);
            Assert.True(vm.PreviewsExpanded);
            Assert.Equal("2", vm.PreviewInput);
            Assert.Equal(6, vm.PreviewItems[^1].Number);
            Assert.Single(transport.Requests, uri => uri.Query == "?p=1");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CoverIsPreparedLocallyAndOnlyExplicitSubmissionUploads()
    {
        using var transport = new PreviewTransport();
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = PreviewGallery(fixture, shell);
        await vm.SearchCoverCommand.ExecuteAsync(null);
        Assert.Same(shell.Online, shell.CurrentPage);
        Assert.True(shell.Online.ShowAdvancedPanel && shell.Online.ShowImageLookup);
        Assert.Contains("#1", shell.Online.ImageName);
        Assert.Empty(transport.Posts);
        await shell.Online.SearchImageCommand.ExecuteAsync(null);
        Assert.Equal("upload", Assert.Single(transport.Posts));
        await vm.SearchCoverCommand.ExecuteAsync(null);
        await shell.Online.LoadAsync(true);
        Assert.Single(transport.Posts);
        Assert.Single(transport.Requests, uri => uri.AbsolutePath == "/sheet.png");
        await shell.Online.LoadSearchImageAsync(Path.Combine(fixture.Root, "absent.png"));
        await shell.Online.SearchImageCommand.ExecuteAsync(null);
        Assert.Single(transport.Posts);
    }

    [AvaloniaFact]
    public async Task EnlargedCoverSharesTheRequestAndClosesInsideTheWindow()
    {
        using var transport = new PreviewTransport();
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = PreviewGallery(fixture, shell);
        var window = new MainWindow(shell) { Width = 540, Height = 420 };
        try
        {
            window.Show();
            var detail = new OnlineGalleryPage(vm, false);
            window.ShowDiagnosticPage(detail);
            Dispatcher.UIThread.RunJobs();
            var cover = detail.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "放大封面");
            cover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(120);
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(window.GetVisualDescendants().OfType<FAContentDialog>());
            var zoom = Assert.IsType<ZoomPanView>(dialog.Content);
            Assert.Same(vm.CoverRequest, zoom.Request);
            Assert.InRange(dialog.Bounds.Width, 1, 540);
            Assert.InRange(dialog.Bounds.Height, 1, 420);
            dialog.Hide();
            for (int i = 0; i < 100 && zoom.Request != null; i++) await Task.Delay(10);
            Assert.Null(zoom.Request);
            Assert.Same(detail, window.NavigationFrame.Content);
            Assert.Empty(transport.Posts);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RatingAndPreviewControlsBindToLiveStateAtMinimumSize()
    {
        using var transport = new PreviewTransport();
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = PreviewGallery(fixture, shell);
        var window = new Window { Width = 540, Height = 420, Content = new OnlineGalleryPage(vm, false) };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var stars = window.GetVisualDescendants().OfType<ComboBox>().Single(b => b.ItemsSource == vm.StarOptions);
            var submit = window.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.RateCommand);
            Assert.False(submit.IsEffectivelyEnabled);
            stars.SelectedIndex = 8;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(4.5, vm.SelectedStars);
            Assert.True(submit.IsEffectivelyEnabled);
            Assert.Empty(transport.Posts);

            await vm.TogglePreviewsCommand.ExecuteAsync(null);
            window.UpdateLayout();
            var next = window.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.NextPreviewCommand);
            next.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            Assert.True(next.IsEffectivelyEnabled);
            await vm.NextPreviewCommand.ExecuteAsync(null);
            Assert.False(next.IsEffectivelyEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RatingUsesHalfStarsOnlyAfterConfirmationAndKeepsPriorValueOnError()
    {
        using var transport = new PreviewTransport();
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = PreviewGallery(fixture, shell);
        vm.SelectedStars = 4.5;
        Assert.Empty(transport.Posts);
        await vm.RateCommand.ExecuteAsync(null);
        Assert.Contains("\"rating\":9", Assert.Single(transport.Posts));
        Assert.Equal(4.5, vm.MyRating);
        Assert.Equal(25, vm.Details?.RatingCount);
        Assert.Contains(vm.Presentation.Metadata, r => r.Label == "评分" && r.Value == 4.25.ToString("F2"));
        transport.RatingResponse = "{}";
        vm.SelectedStars = 0.5;
        await vm.RateCommand.ExecuteAsync(null);
        Assert.Contains("\"rating\":1", transport.Posts.Last());
        Assert.Contains("失败", vm.RatingStatus);
        Assert.Equal(4.5, vm.MyRating);
        transport.RatingResponse = """{"rating_avg":"4.50","rating_cnt":"26"}""";
        await vm.RateCommand.ExecuteAsync(null);
        Assert.Equal(0.5, vm.MyRating);
        Assert.Equal(26, vm.Details?.RatingCount);
        Assert.All(transport.Requests, uri => Assert.Equal("exhentai.org", uri.Host));
    }

    [AvaloniaFact]
    public void MetadataLinksOpenOriginalSiteAndApplyOneSearchCriterion()
    {
        using var transport = new PreviewTransport();
        using var fixture = WithPreviews(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = PreviewGallery(fixture, shell);
        EhGallerySummary? selected = null;
        shell.GalleryRequested += (_, summary) => selected = summary;
        void Open(string label) => vm.Presentation.Metadata.Single(row => row.Label == label).Command!.Execute(null);
        Open("父画廊");
        Assert.Equal(2, selected?.Gid);
        Open("站点新版");
        Assert.Equal(3, selected?.Gid);
        Assert.Equal(EhSite.ExHentai, selected?.Site);
        Open("上传者");
        Assert.Equal(EhSearchMode.Uploader, shell.Online.BuildRequest().Mode);
        Assert.Equal("Alice", shell.Online.Query);
        Open("分类");
        Assert.Equal(1 << (int)EhCategory.Manga, shell.Online.BuildRequest().CategoryMask);
        vm.FindSimilarCommand.Execute(null);
        Assert.Equal("\"Example\"", shell.Online.Query);
        Assert.All(transport.Requests, uri => Assert.Equal("exhentai.org", uri.Host));
        Assert.Empty(transport.Posts);
    }

    [Theory]
    [InlineData("[Team] (Event) Title ch. 1-23 [Translation]", "\"Title\"")]
    [InlineData("{A} ~B~ Name | Other [Translation]", "\"Name\"")]
    public void SimilarSearchStripsMetadataAndFallsBackToArtistThenUploader(string title, string expected)
    {
        var details = new EhGalleryDetails { Title = title, Uploader = "Bob" };
        details.Tags.Add(new() { Namespace = "artist", Name = "Alice" });
        Assert.Equal(expected, OnlineGalleryViewModel.SimilarSearch(details)?.Query);
        details.Title = "[Team]";
        Assert.Equal("artist:Alice", OnlineGalleryViewModel.SimilarSearch(details)?.Query);
        details.Tags.Clear();
        Assert.Equal(EhSearchMode.Uploader, OnlineGalleryViewModel.SimilarSearch(details)?.Mode);
        details.Uploader = "";
        Assert.Null(OnlineGalleryViewModel.SimilarSearch(details));
    }
}
