using EhViewerForPc.Core.Online;
using EhViewerForPc.Services;

namespace EhViewerForPc.Core.Tests;

public sealed class OnlinePreviewTests
{
    // 取自上游 GalleryDetail.html / GalleryDetailNew.html 的两种缩略图结构，替换了地址、作品标识和标题。
    [Fact]
    public void DetailPreservesSpriteCoordinatesPageNumbersAndSafeVersionLinks()
    {
        var details = EhParser.ParseGalleryDetail("""
            <div id="gdd"><table>
              <tr><td>Parent:</td><td><a href="/g/8/abc/">Original</a></td></tr>
              <tr><td>Length:</td><td>31 pages</td></tr>
            </table></div>
            <div id="gnd">
              <a href="https://exhentai.org/g/10/def/">Revised</a> posted on 2026-01-01
              <a href="/g/10/def/">Duplicate</a><a href="/g/9/abc/">This gallery</a>
              <a href="https://example.org/g/11/abc/">Other host</a>
              <a href="javascript:alert(1)">Invalid</a><a href="/g/12/a1b2/">Newest</a>
            </div>
            <table class="ptt"><tr><td><a href="?p=1">2</a></td></tr></table>
            <p class="gpc">Showing 1 - 20 of 31 images</p>
            <div id="gdt" class="gt200">
              <a href="https://e-hentai.org/s/22be9abe3f/9-1">
                <div title="Page 1: 01.jpg" style="width:200px;height:292px;background:transparent url(https://example.org/a.jpg) -0px 0 no-repeat"></div>
              </a>
              <a href="/s/abc/9-2"><div style="width:200px;height:292px;background:transparent url(https://example.org/a.jpg) -200px 0 no-repeat"></div></a>
              <a href="/s/abc/9-2">Duplicate</a>
              <a href="/s/def/9-5"><div style="width:200px;height:133px;background:transparent url(//example.org/b.jpg) 0 0 no-repeat"></div></a>
              <a href="/s/abc/9-8"><img src="data:bad"></a>
              <a href="https://other.invalid/s/abc/9-6"></a>
              <a href="/s/abc/120-7"></a>
            </div>
            <a href="/g/15/abc/?p=88">Comment</a>
            """, EhSite.EHentai, 9, "abc");

        Assert.Equal(8, details.ParentGallery!.Gid);
        Assert.Equal(EhSite.EHentai, details.ParentGallery.Site);
        Assert.Equal([10L, 12L], details.NewVersions.Select(v => v.Gid));
        Assert.Equal(EhSite.ExHentai, details.NewVersions[0].Site);
        var first = Assert.IsType<EhPageList>(details.FirstPreview);
        Assert.Equal(1, first.LastPageIndex);
        Assert.Equal(20, first.GroupSize);
        Assert.True(first.HasMore);
        Assert.Equal([1, 2, 5, 8], first.Pages.Select(p => p.Page));
        Assert.Equal("https://example.org/a.jpg", first.Pages[0].ThumbUrl);
        Assert.Equal(first.Pages[0].ThumbUrl, first.Pages[1].ThumbUrl);
        Assert.Equal((200, 0, 200, 292), (first.Pages[1].ThumbX, first.Pages[1].ThumbY, first.Pages[1].Width, first.Pages[1].Height));
        Assert.Equal("https://example.org/b.jpg", first.Pages[2].ThumbUrl);
        Assert.Empty(first.Pages[3].ThumbUrl);
    }

    [Fact]
    public void LegacyAndLazyThumbnailsKeepTheLastPageAndIgnoreUnrelatedLinks()
    {
        const string html = """
            <p class="gpc">Showing 21 - 22 of 22 images</p>
            <div id="gdt">
              <div style="width:100px;height:140px;background:transparent url('/sheet.jpg') -100px -140px no-repeat">
                <a href="/s/abc/42-21"><img src="/blank.gif"></a>
              </div>
              <a href="/s/def/42-22"><img src="/blank.gif" data-src="/22.jpg" width="160" height="200"></a>
            </div>
            <a href="?p=123">Unrelated</a>
            """;
        Assert.True(EhParser.TryParsePageList(html, EhSite.ExHentai, 1, out var list, out _, 42));
        Assert.Equal(1, list.PageIndex);
        Assert.Equal(1, list.LastPageIndex);
        Assert.False(list.HasMore);
        Assert.Equal((100, 140), (list.Pages[0].ThumbX, list.Pages[0].ThumbY));
        Assert.True(list.Pages[0].IsSprite);
        Assert.False(list.Pages[1].IsSprite);
        Assert.Equal("https://exhentai.org/22.jpg", list.Pages[1].ThumbUrl);
        Assert.False(EhParser.TryParsePageList(html, EhSite.ExHentai, 1, out _, out _, 77));
    }

    [Fact]
    public async Task MissingFinalThumbnailInFirstGroupDoesNotChangePageSize()
    {
        var detail = EhParser.ParseGalleryDetail("""
            <p class="gpc">Showing 1 - 20 of 48 images</p>
            <div id="gdt"><a href="/s/abc/42-1"></a><a href="/s/def/42-19"></a></div>
            """, EhSite.EHentai, 42, "abc");
        Assert.Equal(48, detail.Pages);
        using var index = new OnlinePageIndex(detail.Pages, (_, _) => Task.FromResult(detail.FirstPreview!));
        await index.PrimeAsync(CancellationToken.None);
        Assert.Equal(20, index.PageSize);
    }

    [Fact]
    public async Task ColdJumpSkipsIntermediateGroupsAndDoesNotRoundUpShortFinalGroup()
    {
        var fetched = new List<int>();
        using var index = new OnlinePageIndex(45, (group, _) =>
        {
            fetched.Add(group);
            var list = new EhPageList { PageIndex = group, HasMore = group < 2, LastPageIndex = 2 };
            for (int page = group * 20 + 1; page <= Math.Min(45, (group + 1) * 20); page++)
                list.Pages.Add(new() { Page = page, Hash = "abc", Gid = 42 });
            return Task.FromResult(list);
        });
        Assert.Equal(45, (await index.GetPageAsync(45, CancellationToken.None))?.Page);
        Assert.Equal(45, index.PageCount);
        Assert.Equal([0, 2], fetched);
    }
}
