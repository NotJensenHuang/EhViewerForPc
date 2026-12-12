using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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

public sealed partial class OnlineParityIntegrationTests
{
    private sealed class ManagementTransport : HttpMessageHandler
    {
        public List<string> Posts { get; } = [];
        public string TagRows { get; set; } = "";
        public bool InvalidForm { get; set; }
        public bool Stall { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Removed { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                string body = await request.Content!.ReadAsStringAsync(token);
                Posts.Add(WebUtility.UrlDecode(body));
                Started.TrySetResult();
                if (Stall) await Task.Delay(Timeout.Infinite, token);
            }
            string html = path switch
            {
                "/mytags" when InvalidForm => "<html>login</html>",
                "/mytags" => $"""
                    <form id="usertag_form"><div id="usertags_outer">
                      <div id="usertag_0"><input id="tagname_new"></div>{TagRows}
                    </div><select id="usertag_target"><option value="0">Delete</option></select></form>
                    """,
                "/favorites.php" => "<div>Accepted</div>",
                "/g/41/abc/" => "<h1 id=gn>Full</h1><a id=favoritelink>" + (Removed ? "Add to Favorites" : "Favorite 2") + "</a>",
                "/g/42/abc/" => "<h1 id=gn>Missing favorite state</h1>",
                "/gallerypopups.php" => """<input name="favcat" value="2" checked><textarea name="favnote">Keep</textarea>""",
                _ => throw new HttpRequestException("Unexpected path " + path),
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(html) };
        }
    }

    private static Fixture CreateManagementFixture(ManagementTransport transport) => new(settings =>
    {
        settings.Account.Cookies["ipb_member_id"] = "123";
        settings.Account.Cookies["ipb_pass_hash"] = "fixture";
        return new EhClient(settings, new HttpClient(transport, false), new HttpClient(transport, false));
    });

    private static void SeedSelection(OnlineFeedViewModel feed, bool invalidToken = false)
    {
        var page = new EhGalleryListPage();
        page.Items.Add(new() { Gid = 41, Token = "abc", Title = "First" });
        page.Items.Add(new() { Gid = 42, Token = invalidToken ? "" : "abc", Title = "Second" });
        feed.ApplyPage(page, "https://e-hentai.org/favorites.php", true);
        feed.ToggleSelectionCommand.Execute(null);
        feed.SelectAllCommand.Execute(null);
    }

    [AvaloniaFact]
    public void TagActionsKeepOriginalSiteAndLocalRulesSeparateFromTheAccount()
    {
        using var handler = new ManagementTransport();
        using var fixture = CreateManagementFixture(handler);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = new OnlineGalleryViewModel(fixture.Services, shell, new() { Gid = 8, Token = "abc" });
        var detail = EhParser.ParseGalleryDetail("<h1 id=gn>Fixture</h1>", EhSite.ExHentai, 8, "abc");
        detail.Tags.Add(new() { Namespace = "artist", Name = "two words" });
        detail.Comments.Add(new() { Id = 4, User = "Example" });
        vm.ApplyDetails(detail);
        (EhSite Site, string Term)? target = null;
        shell.MyTagsRequested += (site, term) => target = (site, term);
        var tag = Assert.Single(vm.Presentation.Tags);
        tag.ManageCommand!.Execute(null);
        Assert.Equal((EhSite.ExHentai, "artist:two words"), target);
        tag.HideCommand!.Execute(null);
        tag.HideCommand.Execute(null);
        var filter = Assert.Single(fixture.Services.Settings.Online.Filters);
        Assert.Equal("artist:two words", filter.Text);
        Assert.Equal(FilterTarget.Tag, filter.Target);
        Assert.Single(shell.Settings.Filters);
        Assert.True(filter.Enabled && !filter.Include);
        Assert.Single(vm.Comments).BlockUserCommand.Execute(null);
        Assert.Contains("均已屏蔽", vm.EmptyCommentText);
        Assert.Equal("Example", Assert.Single(shell.Settings.BlockedUsers));
        Assert.Empty(handler.Posts);
    }

    [AvaloniaFact]
    public void LocalHistoryClearProtectsNewReadsAfterConfirmationOpened()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        fixture.Services.Works.Upsert(new WorkRecord { WorkId = "88", Title = "Keep" });
        fixture.Services.Progress.RecordRead("88", 1, 0, 0, 50, false);
        shell.History.Reload();
        shell.History.RequestClearCommand.Execute(null);
        fixture.Services.Progress.Set("88", new() { LastReadUtc = DateTime.UtcNow.AddSeconds(5), PageNumber = 4 });
        shell.History.ConfirmClearCommand.Execute(null);
        Assert.Equal("88", Assert.Single(shell.History.Items).Work.WorkId);
        Assert.Equal(4, fixture.Services.Progress.Get("88")!.PageNumber);
    }

    [AvaloniaFact]
    public void HistoryLimitIsReversibleAndClearingPreservesProgressAndFavorites()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        var progress = fixture.Services.Progress;
        for (int id = 1; id <= 101; id++)
        {
            fixture.Services.Works.Upsert(new WorkRecord
            {
                WorkId = id.ToString(), Gid = id, OriginSite = EhSite.ExHentai, Token = "abc", PageCount = 20,
            });
            progress.RecordRead(id.ToString(), 6, 5, 0.2, 20, false);
        }
        var history = shell.History;
        history.Reload();
        Assert.Equal(101, history.Items.Count);
        history.LimitIndex = 1;
        Assert.Equal(100, history.Items.Count);
        var item = history.Items[0];
        Assert.True(item.CanDownload);
        Assert.Equal(EhSite.ExHentai, item.Summary().Site);
        item.ToggleFavoriteCommand.Execute(null);
        Assert.True(progress.Favorite(item.Work.WorkId));
        history.RequestClearCommand.Execute(null);
        history.CancelClearCommand.Execute(null);
        history.ConfirmClearCommand.Execute(null);
        history.LimitIndex = 0;
        Assert.Equal(101, history.Items.Count);
        history.LimitIndex = 1;
        history.RequestClearCommand.Execute(null);
        history.ConfirmClearCommand.Execute(null);
        Assert.Empty(history.Items);
        Assert.All(progress.Snapshot().Values, p => Assert.True(p.HiddenFromHistory));
        var saved = progress.Get(item.Work.WorkId)!;
        Assert.Equal(6, saved.PageNumber);
        Assert.True(saved.Favorite);
        progress.RecordRead(item.Work.WorkId, 7, 6, 0, 20, false);
        history.Reload();
        Assert.Single(history.Items);
    }

    [AvaloniaFact]
    public async Task LocalFavoritesCanBeDefaultAndOpenedWithoutAccount()
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.Online.DefaultFavoriteSlot = -2;
        using var shell = new ShellViewModel(fixture.Services);
        Assert.True(shell.Favorites.IsLocalFavorites);
        using var detail = new OnlineGalleryViewModel(fixture.Services, shell, new() { Gid = 1, Token = "abc" });
        detail.ApplyDetails(EhParser.ParseGalleryDetail("<h1 id=gn>Cloud</h1>", EhSite.ExHentai, 1, "abc"));
        detail.ToggleLocalFavoriteCommand.Execute(null);
        await shell.Favorites.LoadAsync(true);
        Assert.Equal(EhSite.ExHentai, Assert.Single(shell.Favorites.Items).Summary.Site);
        Assert.Empty(shell.History.Items);
        EhGallerySummary? chosen = null;
        shell.GalleryRequested += (_, gallery) => chosen = gallery;
        shell.Favorites.RandomFavoriteCommand.Execute(null);
        Assert.Equal(1, chosen?.Gid);
        shell.Favorites.FavoriteQuery = "missing";
        await shell.Favorites.SearchFavoritesCommand.ExecuteAsync(null);
        Assert.Empty(shell.Favorites.Items);
    }

    [AvaloniaFact]
    public void CommentVisibilityAndExactBlocklistApplyToOpenDetailsWithoutLosingDraft()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = new OnlineGalleryViewModel(fixture.Services, shell, new() { Gid = 1, Token = "abc" });
        var details = new EhGalleryDetails { Gid = 1, Title = "Mock", Token = "abc", Uploader = "Alice", Rating = 4.5 };
        details.Comments.Add(new() { Id = 1, User = "Alice" });
        details.Comments.Add(new() { Id = 2, User = "alice" });
        details.Comments.Add(new() { Id = 3, User = "Alice2", CanEdit = true });
        vm.ApplyDetails(details);
        vm.CommentText = "保留我的草稿";
        vm.Comments[0].BlockUserCommand.Execute(null);
        Assert.Equal(["alice", "Alice2"], vm.Comments.Select(c => c.User));
        Assert.Equal("Alice", Assert.Single(shell.Settings.BlockedUsers));
        Assert.Empty(fixture.Services.Settings.Online.Filters);
        vm.Comments[1].BlockUserCommand.Execute(null);
        Assert.Single(shell.Settings.BlockedUsers);
        var current = vm.Comments[0];
        shell.Settings.ShowGalleryRating = false;
        Assert.DoesNotContain(vm.Presentation.Metadata, row => row.Label == "评分");
        Assert.Same(current, vm.Comments[0]);
        shell.Settings.ShowGalleryComments = false;
        Assert.Empty(vm.Comments);
        Assert.False(vm.CanRefreshComments);
        shell.Settings.SelectedBlockedUser = "Alice";
        shell.Settings.UnblockUserCommand.Execute(null);
        shell.Settings.ShowGalleryComments = true;
        Assert.Equal(3, vm.Comments.Count);
        Assert.Equal("保留我的草稿", vm.CommentText);
        shell.Settings.ShowGalleryRating = true;
        Assert.Contains(vm.Presentation.Metadata, row => row.Label == "评分");
        shell.Settings.BlockedUserInput = "  alice  ";
        shell.Settings.AddBlockedUserCommand.Execute(null);
        shell.Settings.DefaultFavoriteIndex = 4;
        Assert.Equal(3, vm.DefaultFavoriteSlot);
        var store = new SettingsStore(new AppPaths(Path.Combine(fixture.Root, "copy")));
        Assert.True(store.Save(fixture.Services.Settings, out _));
        var settings = store.Load(out _);
        Assert.Equal(3, settings.Online.DefaultFavoriteSlot);
        Assert.Equal("alice", Assert.Single(settings.Online.BlockedCommentUsers));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MyTagsConfirmAndVerifyOnlyExplicitChanges(bool hide)
    {
        using var handler = new ManagementTransport();
        using var fixture = CreateManagementFixture(handler);
        using var shell = new ShellViewModel(fixture.Services);
        using var vm = new UserTagsViewModel(fixture.Services.Online, shell, EhSite.ExHentai, "artist:a & b");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.CanEdit, vm.Status);
        var prepare = hide ? vm.HideCommand : vm.WatchCommand;
        prepare.Execute(null);
        Assert.Contains("ExHentai", vm.Confirmation);
        vm.CancelCommand.Execute(null);
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(handler.Posts);
        prepare.Execute(null);
        handler.TagRows = $"""
            <div id="usertag_31"><a id="tagpreview_31" title="artist:a &amp; b"></a>
              <input id="tagwatch_31" {(hide ? "" : "checked")}><input id="taghide_31" {(hide ? "checked" : "")}>
              <input name="modify_usertags[]" value="31"><input id="tagweight_31" value="10">
            </div>
            """;
        await vm.ConfirmCommand.ExecuteAsync(null);
        string body = Assert.Single(handler.Posts);
        Assert.Contains("tagname_new=artist:a & b", body);
        Assert.Contains(hide ? "taghide_new=on" : "tagwatch_new=on", body);
        var row = Assert.Single(vm.Rows);
        Assert.Equal(hide, row.Tag.Hidden);
        vm.Input = "ARTIST:A & B";
        prepare.Execute(null);
        Assert.False(vm.Confirming);
        row.RemoveCommand.Execute(null);
        handler.TagRows = "";
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Contains("modify_usertags[]=31", handler.Posts[1]);
        Assert.Contains("usertag_target=0", handler.Posts[1]);
        Assert.Empty(vm.Rows);
        Assert.True(vm.CanEdit);
        vm.WatchCommand.Execute(null);
        handler.InvalidForm = true;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.False(vm.CanEdit);
        Assert.Contains("核实", vm.Status);
    }

    [AvaloniaFact]
    public async Task AccountChangeInvalidatesBothPendingWrites()
    {
        using var handler = new ManagementTransport();
        using var fixture = CreateManagementFixture(handler);
        using var shell = new ShellViewModel(fixture.Services);
        var client = fixture.Services.Online;
        using var tags = new UserTagsViewModel(client, shell, EhSite.EHentai, "artist:example");
        await tags.RefreshCommand.ExecuteAsync(null);
        tags.WatchCommand.Execute(null);
        SeedSelection(shell.Favorites);
        shell.Favorites.PrepareBatchCommand.Execute("RemoveCloud");
        Assert.True(shell.Favorites.CanConfirmBatch);
        client.Session.Clear();
        client.Session.Import(new Dictionary<string, string> { ["ipb_member_id"] = "456", ["ipb_pass_hash"] = "new" });
        await tags.ConfirmCommand.ExecuteAsync(null);
        await shell.Favorites.ConfirmBatchCommand.ExecuteAsync(null);
        Assert.False(tags.CanEdit);
        Assert.Contains("账号", shell.Favorites.BatchErrors);
        Assert.Empty(handler.Posts);
        shell.Favorites.PrepareBatchCommand.Execute("RemoveCloud");
        Assert.False(shell.Favorites.CanConfirmBatch);
    }

    [AvaloniaTheory]
    [InlineData("Move")]
    [InlineData("RemoveCloud")]
    public async Task CloudBatchKeepsUnverifiedItemsAndLeavesNotesOutOfTheRequest(string action)
    {
        using var handler = new ManagementTransport { Removed = action == "RemoveCloud" };
        using var fixture = CreateManagementFixture(handler);
        using var shell = new ShellViewModel(fixture.Services);
        var feed = shell.Favorites;
        SeedSelection(feed);
        feed.BatchTarget = feed.Tabs[2];
        feed.PrepareBatchCommand.Execute(action);
        Assert.True(feed.CanConfirmBatch);
        feed.Items[0].OpenCommand.Execute(null);
        Assert.True(feed.Items[0].SelectedForBatch);
        Assert.Empty(handler.Posts);
        await feed.ConfirmBatchCommand.ExecuteAsync(null);
        Assert.Equal(2, handler.Posts.Count);
        Assert.Contains("modifygids[]=41", handler.Posts[0]);
        Assert.Contains(handler.Removed ? "ddact=delete" : "ddact=fav2", handler.Posts[0]);
        Assert.DoesNotContain("favnote", handler.Posts[0]);
        var remaining = Assert.Single(feed.Items);
        Assert.Equal(42, remaining.Gid);
        Assert.True(remaining.SelectedForBatch);
        Assert.Contains("#42", feed.BatchErrors);
        Assert.True(feed.CanSelectItems);
    }

    [AvaloniaFact]
    public async Task CancellingBatchLeavesInFlightAndUnprocessedItemsChecked()
    {
        using var handler = new ManagementTransport { Stall = true };
        using var fixture = CreateManagementFixture(handler);
        using var shell = new ShellViewModel(fixture.Services);
        var feed = shell.Favorites;
        SeedSelection(feed);
        feed.PrepareBatchCommand.Execute("RemoveCloud");
        var operation = feed.ConfirmBatchCommand.ExecuteAsync(null);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        feed.CancelBatchCommand.Execute(null);
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(handler.Posts);
        Assert.All(feed.Items, item => Assert.True(item.SelectedForBatch));
        Assert.Contains("已停止", feed.BatchMessage);
        Assert.False(feed.BatchBusy);
    }

    [AvaloniaFact]
    public async Task LocalCollectionUsesExistingProgressAndNeverOverwritesCloudNotes()
    {
        using var handler = new ManagementTransport();
        using var fixture = CreateManagementFixture(handler);
        using var shell = new ShellViewModel(fixture.Services);
        var feed = shell.Favorites;
        SeedSelection(feed);
        Assert.Equal("清空选择", feed.SelectAllLabel);
        feed.Items[1].OpenCommand.Execute(null);
        Assert.Equal("全选已加载", feed.SelectAllLabel);
        feed.PrepareBatchCommand.Execute("SaveLocal");
        await feed.ConfirmBatchCommand.ExecuteAsync(null);
        Assert.True(fixture.Services.Progress.Favorite("41"));
        Assert.False(fixture.Services.Progress.Favorite("42"));
        Assert.Equal(2, feed.Items.Count);
        feed.ToggleSelectionCommand.Execute(null);
        feed.SelectedTab = feed.Tabs.Single(tab => tab.Key == "local");
        await feed.LoadAsync(true);
        Assert.Equal(41, Assert.Single(feed.Items).Gid);
        feed.ToggleSelectionCommand.Execute(null);
        feed.SelectAllCommand.Execute(null);
        feed.BatchTarget = feed.Tabs[3];
        feed.PrepareBatchCommand.Execute("CopyCloud");
        await feed.ConfirmBatchCommand.ExecuteAsync(null);
        Assert.Contains("#41", feed.BatchErrors);
        Assert.True(feed.Items[0].SelectedForBatch);
        Assert.Empty(handler.Posts);
        feed.PrepareBatchCommand.Execute("RemoveLocal");
        await feed.ConfirmBatchCommand.ExecuteAsync(null);
        Assert.False(fixture.Services.Progress.Favorite("41"));
        Assert.Empty(feed.Items);
        Assert.Empty(handler.Posts);
    }

    [AvaloniaFact]
    public async Task BatchQueuePreservesPausedTasksAndReportsInvalidEntries()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        var manager = fixture.Services.Downloads;
        var summary = new EhGallerySummary { Gid = 41, Site = EhSite.ExHentai, Token = "abc", Title = "One" };
        var added = manager.EnqueueBatch([summary, summary], ImageQuality.Original, default, startImmediately: false);
        Assert.Equal(41, Assert.Single(added.Added));
        var first = Assert.IsType<DownloadTask>(manager.FindTask(41));
        Assert.Equal(EhSite.ExHentai, first.Site);
        Assert.True(first.NeedsGalleryDetails);
        first.State = DownloadState.Paused;
        var feed = shell.Online;
        SeedSelection(feed, invalidToken: true);
        feed.PrepareBatchCommand.Execute("Download");
        await feed.ConfirmBatchCommand.ExecuteAsync(null);
        Assert.Equal(DownloadState.Paused, first.State);
        Assert.Equal(ImageQuality.Original, first.Quality);
        Assert.False(feed.Items[0].SelectedForBatch);
        Assert.True(feed.Items[1].SelectedForBatch);
        Assert.Contains("#42", feed.BatchErrors);
        Assert.Contains("跳过 1", feed.BatchMessage);
        Assert.Throws<IOException>(() => manager.EnqueueBatch([summary], ImageQuality.Original, default, expectedRoot: "different"));
        Assert.Throws<OperationCanceledException>(() => manager.EnqueueBatch([summary], ImageQuality.Original, new(true)));
    }

    [AvaloniaTheory]
    [InlineData(920, false)]
    [InlineData(740, true)]
    [InlineData(640, false)]
    [InlineData(540, true)]
    [InlineData(540, false)]
    public void ManagementControlsFitAtCompactWidths(int width, bool light)
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        var feed = shell.Favorites;
        SeedSelection(feed);
        var window = new Window { Width = width, Height = 420, RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Content = new OnlineFeedPage { DataContext = feed };
            window.Show();
            CheckControls();
            feed.PrepareBatchCommand.Execute("Download");
            CheckControls();
            using var tags = new UserTagsViewModel(fixture.Services.Online, shell, EhSite.EHentai, "artist:example");
            window.Content = new UserTagsPage(tags, false);
            CheckControls();
        }
        finally { window.Close(); }

        void CheckControls()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0).ToList();
            Assert.NotEmpty(buttons);
            foreach (var button in buttons)
            {
                if (button.TranslatePoint(default, window) is not { } point || point.Y >= window.ClientSize.Height) continue;
                Assert.InRange(point.X, -1, window.ClientSize.Width - button.Bounds.Width + 1);
            }
        }
    }
}
