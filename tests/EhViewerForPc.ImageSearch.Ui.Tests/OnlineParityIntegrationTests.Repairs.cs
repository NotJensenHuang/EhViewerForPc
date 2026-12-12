using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EhViewerForPc.Controls;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;
using EhViewerForPc.Views;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    private sealed class RepairTransport : HttpMessageHandler
    {
        public List<string> Posts { get; } = [];
        public bool MissingSource { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            if (request.Method == HttpMethod.Post) Posts.Add(WebUtility.UrlDecode(body));
            string result = body switch
            {
                _ when body.Contains("geteditcomment") => MissingSource ? "{}" :
                    """{"comment_id":42,"editable_comment":"<textarea name='commenttext_edit'> [b]Hello[/b]\n[url=/g/2/abc/]link[/url] </textarea>"}""",
                _ when body.Contains("votecomment") => """{"comment_id":42,"comment_vote":0,"comment_score":9}""",
                _ when body.Contains("gtoken") => """{"tokenlist":[{"gid":2,"token":"abc"}]}""",
                _ when body.Contains("gdata") => """{"gmetadata":[{"gid":42,"tags":["artist:alice"],"uploader":"Alice"}]}""",
                _ when body.Contains("dltype") => """<script>document.location = "https://test.hath.network/continue"</script>""",
                _ when request.RequestUri!.AbsolutePath == "/continue" => """<a href="/ready.zip">Click Here To Start Downloading</a>""",
                _ when body.Contains("hathdl_xres") => """<p>Queued</p>""",
                _ => """<h1 id="gn">Mock</h1><div id="gdd"><table><tr><td>Length:</td><td>3 pages</td></tr></table></div><div id="cdiv"></div>""",
            };
            if (request.RequestUri!.AbsolutePath == "/ready.zip")
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent([80, 75, 3, 4, 1, 2]) };
            return new(HttpStatusCode.OK) { Content = new StringContent(result) };
        }
    }

    private static Fixture SignedIn(RepairTransport transport) => new(settings =>
    {
        settings.Account.Cookies["ipb_member_id"] = "123";
        settings.Account.Cookies["ipb_pass_hash"] = "fixture";
        return new EhClient(settings, new HttpClient(transport, false), new HttpClient(transport, false));
    });

    private static OnlineGalleryViewModel WithComment(Fixture fixture, ShellViewModel shell)
    {
        var vm = new OnlineGalleryViewModel(fixture.Services, shell, new() { Gid = 1, Token = "abc" });
        var details = EhParser.ParseGalleryDetail("""
            <h1 id="gn">Mock</h1><div id="cdiv"><div class="c1">
            <div class="c4"><a style="color:green">Vote+</a><a>Edit</a></div>
            <div class="c6" id="comment_42"><a href="/g/2/abc/">Gallery</a> <a href="/s/0123456789/2-3">Page</a><br>More text.</div>
            </div></div>
            """, EhSite.ExHentai, 1, "abc");
        details.ApiUid = 123;
        details.ApiKey = "fixture";
        vm.ApplyDetails(details);
        return vm;
    }

    [AvaloniaFact]
    public async Task FilterMetadataOnlyRequestsMissingRowsAndHonorsCancellation()
    {
        using var transport = new RepairTransport();
        using var fixture = SignedIn(transport);
        var client = fixture.Services.Online;
        var page = new EhGalleryListPage();
        var first = new EhGallerySummary { Gid = 42, Token = "abc" };
        page.Items.Add(first);
        page.Items.Add(new() { Gid = 43, Token = "def", Tags = { "artist:bob" } });
        using var cancel = new CancellationTokenSource();
        await client.FillFilterMetadataAsync(page, [new() { Text = "alice", Target = FilterTarget.Title }], cancel.Token);
        Assert.Empty(transport.Posts);
        FilterRule[] rules = [new() { Text = "artist:alice" }];
        Assert.Equal(0, await client.FillFilterMetadataAsync(page, rules, cancel.Token));
        Assert.DoesNotContain("def", Assert.Single(transport.Posts));
        Assert.False(EhFilter.IsVisible(first, rules));
        await client.FillFilterMetadataAsync(page, rules, cancel.Token);
        Assert.Single(transport.Posts);
        first.Tags.Clear();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.FillFilterMetadataAsync(page, rules, cancel.Token));
        Assert.Single(transport.Posts);
    }

    [AvaloniaFact]
    public async Task EditPreservesDraftAndOriginalAndRespectsVotePermissions()
    {
        using var transport = new RepairTransport { MissingSource = true };
        using var fixture = SignedIn(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = WithComment(fixture, shell);
        var item = Assert.Single(vm.Comments);
        vm.CommentText = "草稿";
        Assert.False(vm.CanPostComment);
        await item.EditCommand.ExecuteAsync(null);
        Assert.False(vm.IsEditingComment);
        Assert.Equal("草稿", vm.CommentText);
        Assert.Contains("geteditcomment", Assert.Single(transport.Posts));
        Assert.Equal("撤销赞成", item.UpText);
        Assert.False(item.CanVoteDown);
        await item.VoteDownCommand.ExecuteAsync(null);
        Assert.Single(transport.Posts);
        await item.VoteUpCommand.ExecuteAsync(null);
        Assert.Equal("赞成", item.UpText);
        Assert.Equal("+9", item.ScoreText);
        transport.MissingSource = false;
        await item.EditCommand.ExecuteAsync(null);
        Assert.True(vm.IsEditingComment);
        Assert.True(vm.CanPostComment);
        Assert.Equal(" [b]Hello[/b]\n[url=/g/2/abc/]link[/url] ", vm.CommentText);
        vm.CancelEditCommand.Execute(null);
        Assert.Equal("草稿", vm.CommentText);
        await item.EditCommand.ExecuteAsync(null);
        await vm.PostCommentCommand.ExecuteAsync(null);
        Assert.Contains("commenttext_edit= [b]Hello[/b]\n[url=/g/2/abc/]link[/url] ", transport.Posts[^1]);
        Assert.Contains("edit_comment=42", transport.Posts[^1]);
        Assert.Equal("草稿", vm.CommentText);
        Assert.False(vm.IsEditingComment);
    }

    [AvaloniaFact]
    public void CommentClickKeyboardAndSelectionReachTheCorrectDestination()
    {
        using var transport = new RepairTransport();
        using var fixture = SignedIn(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = WithComment(fixture, shell);
        var galleries = new List<EhGallerySummary>();
        shell.GalleryRequested += (_, summary) => galleries.Add(summary);
        OnlineCardReadRequest? read = null;
        shell.CardReadRequested += (_, request) => read = request;
        var block = new CommentBody { Item = vm.Comments[0], VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        var window = new Window { Content = block, Width = 540, Height = 420 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var point = new Point(5, 6);
            Assert.Equal("https://exhentai.org/g/2/abc/", block.LinkAt(point)?.AbsoluteUri);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(EhSite.ExHentai, Assert.Single(galleries).Site);
            window.MouseDown(point, MouseButton.Left);
            window.MouseMove(new Point(48, 7));
            window.MouseUp(new Point(48, 7), MouseButton.Left);
            Assert.Single(galleries);
            block.SelectAll();
            Assert.Equal(vm.Comments[0].Text, block.SelectedText);
            Assert.Contains("https://exhentai.org/g/2/abc/", vm.Comments[0].CopyText());
            block.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            block.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            block.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Equal(3, read?.Page);
            Assert.Equal("0123456789", read?.PageHash);
            Assert.Equal(EhSite.ExHentai, read?.Summary.Site);
            shell.Online.Query = "https://lofi.e-hentai.org/mpv/42/abc/#p7";
            shell.Online.SearchCommand.Execute(null);
            Assert.Equal(7, read?.Page);
            Assert.Equal(EhSite.EHentai, read?.Summary.Site);
            vm.OpenCommentLink(new Uri("https://exhentai.org/tag/artist%3Atest+name"));
            Assert.Equal("https://exhentai.org/tag/artist%3Atest%20name", shell.Online.BuildUrl(0));
            vm.OpenCommentLink(new Uri("https://exhentai.org/uploader/test%2Bname"));
            Assert.Equal("https://exhentai.org/uploader/test%2Bname", shell.Online.BuildUrl(0));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ArchiveRequiresExplicitConfirmationOfCurrentChoice()
    {
        using var transport = new RepairTransport();
        using var fixture = SignedIn(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = new ArchiveViewModel(fixture.Services, shell, new() { Gid = 1, Token = "abc" });
        var page = new EhArchivePage();
        page.Options.Add(new() { Key = "org", Label = "Original", DownloadCheck = "Download Original Archive", Cost = "10 GP" });
        page.Options.Add(new() { Key = "org", Label = "Original" });
        vm.ApplyPage(page);
        await vm.ConfirmRequestCommand.ExecuteAsync(null);
        vm.RequestCommand.Execute(null);
        Assert.True(vm.Confirming);
        vm.SelectedOption = vm.Options[1];
        await vm.ConfirmRequestCommand.ExecuteAsync(null);
        Assert.Empty(transport.Posts);
        vm.RequestCommand.Execute(null);
        vm.CancelRequestCommand.Execute(null);
        await vm.ConfirmRequestCommand.ExecuteAsync(null);
        Assert.Empty(transport.Posts);
        vm.SelectedOption = vm.Options[0];
        vm.RequestCommand.Execute(null);
        await vm.ConfirmRequestCommand.ExecuteAsync(null);
        Assert.Equal("dltype=org&dlcheck=Download Original Archive", Assert.Single(transport.Posts));
        Assert.Equal("https://test.hath.network/ready.zip", vm.DownloadUrl);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "downloads", "archives", "ready.zip")), vm.StatusText);
        vm.SelectedOption = vm.Options[1];
        vm.RequestCommand.Execute(null);
        await vm.ConfirmRequestCommand.ExecuteAsync(null);
        Assert.Equal("hathdl_xres=org", transport.Posts[^1]);
        Assert.Equal("归档请求已提交", vm.StatusText);
    }

    [AvaloniaTheory]
    [InlineData(920, true)]
    [InlineData(740, false)]
    [InlineData(640, true)]
    [InlineData(540, false)]
    [InlineData(540, true)]
    public void OnlinePageBindsCommentAndArchiveInNarrowWindows(int width, bool light)
    {
        using var transport = new RepairTransport();
        using var fixture = SignedIn(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = WithComment(fixture, shell);
        using var archive = new ArchiveViewModel(fixture.Services, shell, vm.Details!);
        Application.Current!.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = new Window { Width = width, Height = 420, Content = new OnlineGalleryPage(vm, false) };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var block = Assert.Single(window.GetVisualDescendants().OfType<CommentBody>());
            Assert.Same(vm.Comments[0], block.Item);
            Assert.InRange(block.Bounds.Width, 10, width);
            Assert.NotNull(block.LinkBrush);
            var page = new EhArchivePage();
            page.Options.Add(new() { Key = "org", Label = "Original", Cost = "10 GP", DownloadCheck = "Download Original Archive" });
            archive.ApplyPage(page);
            window.Content = new ArchivePage(archive, false);
            archive.RequestCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var confirm = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Command == archive.ConfirmRequestCommand);
            Assert.True(confirm.IsEffectivelyVisible);
            Assert.InRange(confirm.Bounds.Width, 10, width);
            Assert.Empty(transport.Posts);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PageLinkResolvesTokenAndOpensRequestedReaderPage()
    {
        using var transport = new RepairTransport();
        using var fixture = SignedIn(transport);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = WithComment(fixture, shell);
        var window = new MainWindow(shell) { Width = 740, Height = 600 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            vm.OpenCommentLink(new Uri("https://exhentai.org/s/0123456789/2-3"));
            for (int i = 0; i < 100 && window.ActiveReader == null; i++) await Task.Delay(10);
            Assert.Contains("[[2,\"0123456789\",3]]", Assert.Single(transport.Posts, p => p.Contains("gtoken")));
            Assert.Equal(3, window.ActiveReader?.ViewModel.CurrentPageNumber);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CardKeepsReadingSeparateAndShowsBothFavoriteSources()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        var summary = new EhGallerySummary { Gid = 42, Token = "abc" };
        var page = new EhGalleryListPage();
        page.Items.Add(summary);
        shell.Online.ApplyPage(page, "https://e-hentai.org/", true);
        var card = Assert.Single(shell.Online.Items);
        Assert.False(card.IsFavorite);
        card.ApplyProgress(new ReadingProgress { Favorite = true });
        Assert.Equal("♥ 本地", card.FavoriteBadge);
        card.SetCloudFavorite(true);
        Assert.Equal("♥ 云端和本地", card.FavoriteBadge);
        card.ApplyProgress(null);
        Assert.Equal("♥ 云端", card.FavoriteBadge);
        EhGallerySummary? opened = null;
        OnlineCardReadRequest? read = null;
        shell.GalleryRequested += (_, item) => opened = item;
        shell.CardReadRequested += (_, request) => read = request;
        card.ReadOnlineCommand.Execute(null);
        Assert.Null(opened);
        Assert.Same(summary, read?.Summary);
        card.OpenCommand.Execute(null);
        Assert.Same(summary, opened);
    }
}
