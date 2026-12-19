using Avalonia.Headless.XUnit;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    [AvaloniaFact]
    public async Task FeedSelectsExactTagsAndPopsOneLayerWithoutLosingTheSite()
    {
        using var fixture = CreateManagementFixture(new());
        fixture.Services.Settings.Online.StartTab = 2;
        using var shell = new ShellViewModel(fixture.Services);
        var feed = shell.Online;
        Assert.Equal("watched", feed.SelectedTab?.Key);
        feed.JumpPosition = "0";
        await feed.JumpListCommand.ExecuteAsync(null);
        Assert.Contains("正整数", feed.StatusText);
        feed.PickTagCommand.Execute(new TagLookupItem("artist:first last", "甲"));
        feed.PickTagCommand.Execute(new TagLookupItem("group:two", "乙"));
        feed.ApplyTagsCommand.Execute(null);
        Assert.Equal("artist:\"first last$\" group:\"two$\"", feed.Query);
        Assert.Empty(feed.PickedTags);
        feed.StackTags = true;
        feed.RunLinkedSearch(EhSite.EHentai, new() { Mode = EhSearchMode.Tag, Query = "artist:first last" });
        feed.RunLinkedSearch(EhSite.EHentai, new() { Mode = EhSearchMode.Tag, Query = "group:two" });
        Assert.Contains("f_search=", feed.BuildUrl(0));
        Assert.True(feed.TryPopTag());
        Assert.Contains("/tag/artist%3Afirst%20last", feed.BuildUrl(0));
        Assert.True(feed.TryPopTag());
        Assert.False(feed.TryPopTag());
        feed.OpenRankingCommand.Execute(new EhRankingEntry("1. ranked name", ""));
        Assert.Equal("ranked name", feed.Query);
    }

    [AvaloniaTheory]
    [InlineData("", true)]
    [InlineData("aaaaaaaaaa", true)]
    [InlineData("bbbbbbbbbb", false)]
    public async Task SavingAnOnlineFavoriteKeepsNavigationSeparateFromUnverifiedDetails(
        string previousToken, bool unverified)
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.Online.DefaultFavoriteSlot = -2;
        fixture.Services.Works.Upsert(new WorkRecord
        {
            WorkId = "31", Gid = 31, Token = previousToken,
            Metadata = new GalleryMetadata { Language = "Chinese", Tags = ["language:chinese"] },
        });
        using var shell = new ShellViewModel(fixture.Services);
        var page = new EhGalleryListPage();
        page.Items.Add(new EhGallerySummary { Gid = 31, Title = "在线收藏", Token = "bbbbbbbbbb" });
        shell.Online.ApplyPage(page, "fixture", true);
        Assert.Single(shell.Online.Items).FavoriteLocalCommand.Execute(null);
        Assert.True(fixture.Services.Progress.Favorite("31"));
        var work = Assert.IsType<WorkRecord>(fixture.Services.Works.Get("31"));
        Assert.Equal("bbbbbbbbbb", work.Token);
        Assert.Equal(unverified, work.Metadata!.LanguageUnverified);
        Assert.Equal("Chinese", work.Metadata?.Language);
        Assert.Equal("language:chinese", Assert.Single(work.Metadata!.Tags));
        await shell.Favorites.LoadAsync(true);
        Assert.Equal("bbbbbbbbbb", Assert.Single(shell.Favorites.Items).Summary.Token);
    }

    [AvaloniaFact]
    public async Task CardUsesTranslatedTitleAndTagsAndCanSaveWithoutCreatingReadingProgress()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        var feed = shell.Online;
        var page = new EhGalleryListPage();
        var summary = new EhGallerySummary { Gid = 31, Title = "English", JapaneseTitle = "日本語", Pages = 7, Token = "abc" };
        summary.Tags.Add("artist:one");
        page.Items.Add(summary);
        feed.ApplyPage(page, "fixture", true);
        var item = Assert.Single(feed.Items);
        feed.PreferJapanese = true;
        feed.ShowPageCounts = false;
        Assert.Equal("日本語", item.Title);
        Assert.Empty(item.MetaText);
        await item.ShowTagsCommand.ExecuteAsync(null);
        Assert.Equal("artist:one", Assert.Single(feed.CardTags).Term);
        item.FavoriteLocalCommand.Execute(null);
        var progress = fixture.Services.Progress;
        Assert.True(progress.Favorite("31"));
        progress.RecordVisit("31");
        Assert.Equal(default, progress.Get("31")!.LastReadUtc);
        Assert.NotEqual(default, progress.Get("31")!.HistoryUtc);
        progress.HideHistoryThrough(DateTime.UtcNow);
        Assert.True(progress.Get("31")!.HiddenFromHistory);
        Assert.True(progress.Favorite("31"));
    }

    [AvaloniaFact]
    public void OnlySiteImageHostsOfferManualPreviewsAndTagDefinitionsStayPlainText()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        using var owner = new OnlineGalleryViewModel(fixture.Services, shell, new() { Gid = 31, Token = "a" });
        var comment = new CommentItemViewModel(new()
        {
            Parts = [new("image", Image: new("https://ehgt.org/x.jpg")), new("external", Image: new("https://ehgt.org.example.com/img"))]
        }, owner);
        Assert.Single(comment.PreviewLinks);
        Assert.Null(comment.CommentImage);
        comment.PreviewImageCommand.Execute(null);
        Assert.NotNull(comment.CommentImage);
        comment.PreviewImageCommand.Execute(null);
        Assert.Null(comment.CommentImage);
        var database = TagTranslationParser.Parse("""{"data":[{"namespace":"artist","data":{"first":{"name":"甲","intro":"示例定义"}}}]}""");
        Assert.Equal("示例定义", database.Definitions["artist:first"]);
    }
}
