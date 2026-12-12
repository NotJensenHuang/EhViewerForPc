using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.Core.Tests;

public sealed class OnlineManagementTests
{
    [Fact]
    public void MpvUsesOnlyAnEntireValidKeyListInPageOrder()
    {
        const string html = """<script>var imagelist = [{"k":"aaa"},{"k":"bbb"}];</script>""";
        var pages = EhParser.ParseMultiPageTokens(html, EhSite.ExHentai, 42, 2);
        Assert.Equal("https://exhentai.org/s/bbb/42-2", pages[1].PageUrl);
        Assert.Empty(EhParser.ParseMultiPageTokens(html, EhSite.ExHentai, 42, 3));
        Assert.Empty(EhParser.ParseMultiPageTokens(html.Replace("aaa", "../"), EhSite.ExHentai, 42, 2));
    }

    [Fact]
    public void FavoriteGroupsAreMatchedBySlotWithTheCurrentSortAndCursor()
    {
        string groups = string.Concat(Enumerable.Range(0, 10).Select(slot => $"""
            <div class="fp" onclick="document.location='https://e-hentai.org/favorites.php?favcat={slot}'">
              <div>{slot + 10}</div><div class="i"></div><div>Group {slot}</div>
            </div>
            """));
        string html = $"""
            <div class="ido">{groups}<div class="fp">All</div>
              <div class="searchnav"><select onchange="document.location='?inline_set=fs_'+this.value">
                <option value="p">Published Time</option><option value="f" selected>Favorited Time</option>
              </select><a id="unext" href="/favorites.php?next=123">Next</a></div>
            </div>
            """;
        var page = EhParser.ParseGalleryList(html, EhSite.EHentai, 0);
        Assert.Equal(10, page.FavoriteGroups.Count);
        Assert.Equal(new EhFavoriteGroup("Group 2", 12), page.FavoriteGroups[2]);
        Assert.Equal("f", page.FavoriteOrder);
        Assert.Equal("https://e-hentai.org/favorites.php?next=123", page.NextUrl);
        Assert.Empty(EhParser.ParseGalleryList(html.Replace("favcat=3", "favcat=5"), EhSite.EHentai, 0).FavoriteGroups);
    }

    [Fact]
    public void FavoritesUseTheSiteSearchAndSortParametersOnlyWhenRequested()
    {
        Assert.Equal("https://e-hentai.org/favorites.php", EhUrls.Favorites(EhSite.EHentai, -1, null, 0));
        Assert.Equal("https://exhentai.org/favorites.php?favcat=2&page=3&f_search=a%20%26%20b&sn=on&st=on&sf=on",
            EhUrls.Favorites(EhSite.ExHentai, 2, new() { Query = "a & b" }, 3));
        Assert.Equal("https://e-hentai.org/favorites.php?inline_set=fs_p", EhUrls.Favorites(EhSite.EHentai, -1, null, 0, "p"));
        Assert.Equal("https://e-hentai.org/favorites.php?seek=2026-01-31",
            EhUrls.Favorites(EhSite.EHentai, -1, null, 0, seek: new DateOnly(2026, 1, 31)));
    }

    // 根据上游 MyTagList.html 精简，保留站点标识、字段命名和选中状态。
    private const string Tags = """
        <form id="usertag_form"><div id="usertags_outer">
          <div id="usertag_0"><input id="tagname_new"></div>
          <div id="usertag_124">
            <a id="tagpreview_124" title="artist:one &amp; two">name</a>
            <input id="tagwatch_124" checked="checked"><input id="taghide_124">
            <input id="tagweight_124" value="-20"><input name="modify_usertags[]" value="124">
          </div>
          <div id="usertag_3">
            <a id="tagpreview_3" title="language:english"></a>
            <input id="tagwatch_3"><input id="taghide_3" checked>
            <input name="modify_usertags[]" value="3" disabled>
          </div>
        </div><select id="usertag_target"><option value="0">Delete</option></select></form>
        """;

    [Fact]
    public void UserTagsReadEachRowByIdAndRespectRemovalAvailability()
    {
        var tags = EhParser.ParseUserTags(Tags);
        Assert.Equal(new EhUserTag(124, "artist:one & two", true, false, -20, true), tags[0]);
        Assert.Equal(new EhUserTag(3, "language:english", false, true, 0, false), tags[1]);
        Assert.False(EhParser.ParseUserTags(Tags.Replace("value=\"0\"", "value=\"2\""))[0].CanRemove);
    }

    [Theory]
    [InlineData("usertag_form")]
    [InlineData("usertags_outer")]
    [InlineData("tagname_new")]
    [InlineData("tagpreview_124")]
    [InlineData("tagwatch_124")]
    [InlineData("usertag_target")]
    public void IncompleteTagResponseCannotConfirmDeletion(string missing)
    {
        Assert.Throws<EhException>(() => EhParser.ParseUserTags(Tags.Replace(missing, "missing")));
    }

    [Fact]
    public void OnlinePreferencesPreserveCaseAndNormalizeLegacyDefaults()
    {
        var online = new OnlineSettings { DefaultFavoriteSlot = 17, BlockedCommentUsers = [" A ", "A", "a", " "] };
        online.Normalize();
        Assert.True(online.ShowGalleryComments && online.ShowGalleryRating);
        Assert.Equal(-1, online.DefaultFavoriteSlot);
        Assert.Equal(["A", "a"], online.BlockedCommentUsers.Order(StringComparer.Ordinal));
        Assert.Empty(online.Filters);
    }
}
