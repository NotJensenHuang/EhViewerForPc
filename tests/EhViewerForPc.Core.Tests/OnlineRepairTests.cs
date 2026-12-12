using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;

namespace EhViewerForPc.Core.Tests;

public sealed class OnlineRepairTests
{
    [Fact]
    public void CommentPreservesFormattingAndNormalizesOnlyWebTargets()
    {
        const string html = """
            <div id="cdiv"><div class="c1">
              <div class="c4"><a style="color:red">Vote-</a><a>Edit</a></div>
              <div class="c8">Last edited on <strong>27 March 2023, 12:39</strong>.</div>
              <div class="c6" id="comment_12"><a href="/g/42/abc/"><strong>点这里</strong></a><br>看 https://example.org/?a=1&amp;b=2。<i>说明</i><img src="//example.org/a.jpg" alt="图"></div>
            </div></div>
            """;
        EhComment comment = Assert.Single(EhParser.ParseGalleryDetail(html, EhSite.ExHentai, 1, "abc").Comments);
        Assert.Equal("点这里\n看 https://example.org/?a=1&b=2。说明图", comment.Text);
        Assert.Equal("https://exhentai.org/g/42/abc/", comment.Parts[0].Link?.AbsoluteUri);
        Assert.Equal(CommentStyle.Bold, comment.Parts[0].Style);
        Assert.Equal("https://example.org/?a=1&b=2", comment.Parts.Single(p => p.Text.StartsWith("https")).Link?.AbsoluteUri);
        Assert.Equal(CommentStyle.Italic, comment.Parts[^2].Style);
        Assert.Equal("https://example.org/a.jpg", comment.Parts[^1].Link?.AbsoluteUri);
        Assert.True(comment.CanEdit);
        Assert.Equal("27 March 2023, 12:39", comment.EditedAt);
        Assert.False(comment.CanVoteUp);
        Assert.True(comment.CanVoteDown);
        Assert.Equal(-1, comment.Vote);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///c:/page")]
    [InlineData("https://e-hentai.org@other.test/g/1/abc")]
    [InlineData("data:text/plain,hi")]
    [InlineData("https://example.org\\file")]
    public void InvalidTargetDoesNotReactivateAnchorText(string link)
    {
        var page = EhParser.ParseGalleryDetail($"""
            <div id="cdiv"><div class="c1"><div class="c6"><a href="{link}">https://example.org</a></div></div></div>
            """, EhSite.EHentai, 1, "test");
        Assert.Null(Assert.Single(Assert.Single(page.Comments).Parts).Link);
        Assert.False(page.CanPostComment);
    }

    [Fact]
    public void OriginalComesFromMatchingTextareaWithWhitespaceAndEntitiesIntact()
    {
        const string json = """
            {"comment_id":12,"editable_comment":"<textarea name='commenttext_edit'>  [url=/g/42/abc/]原文[/url]\n&amp;amp; &lt;tag&gt;  </textarea>"}
            """;
        Assert.Equal("  [url=/g/42/abc/]原文[/url]\n&amp; <tag>  ", EhParser.ParseEditableComment(json, 12));
        Assert.Throws<EhException>(() => EhParser.ParseEditableComment(json, 13));
        Assert.Throws<EhException>(() => EhParser.ParseEditableComment(json.Replace("commenttext_edit", "commenttext_new"), 12));
        Assert.Throws<EhException>(() => EhParser.ParseEditableComment("<html>", 12));
        Assert.Throws<EhException>(() => EhParser.ParseEditableComment("""{"error":"denied"}""", 12));
    }

    [Fact]
    public void VoteRequiresConfirmedIdScoreAndDirection()
    {
        const string json = """{"comment_id":12,"comment_score":-19,"comment_vote":0}""";
        var result = EhParser.ParseCommentVote(json, 12);
        Assert.True(result.Success);
        Assert.Equal(-19, result.Score);
        Assert.Equal(0, result.Vote);
        Assert.False(EhParser.ParseCommentVote(json, 13).Success);
        Assert.False(EhParser.ParseCommentVote(json.Replace("comment_vote", "other"), 12).Success);
    }

    // 与移动端 ArchiveDownloadDialogEh / Ex 样本相同，H@H 表单关闭后才出现选项表格。
    [Fact]
    public void ArchiveOptionsKeepDestinationTokenCostAndFieldsSeparate()
    {
        var page = EhParser.ParseArchivePage("""
            <p>Current Funds:</p><p>100 GP [<a>?</a>] &nbsp; 120 Credits [<a>?</a>]</p>
            <div><div>Download Cost: <strong>20 GP</strong></div>
              <form action="archiver.php?gid=42&amp;or=a%2Fb" method="post">
                <input type="hidden" name="dltype" value="org">
                <input type="submit" name="dlcheck" value="Download Original Archive">
              </form><p>Estimated Size: <strong>20 MiB</strong></p></div>
            <form id="hathdl_form" action="archiver.php?gid=42" method="post"><input name="hathdl_xres"></form>
            <table><tr><td><p><a href="#" onclick="return do_hathdl('org')">Original</a></p><p>20 MiB</p><p>Free</p></td>
            <td><p><a onclick="return do_hathdl('800')">800x</a></p><p>8 MiB</p><p>Free</p></td></tr></table>
            """, EhSite.EHentai);
        Assert.Equal(3, page.Options.Count);
        Assert.Contains("120 Credits", page.Funds);
        Assert.Contains("100 GP", page.Funds);
        var direct = page.Options[0];
        Assert.True(direct.IsDirect);
        Assert.Equal("20 GP", direct.Cost);
        Assert.Equal("20 MiB", direct.Size);
        Assert.Equal("a/b", direct.Or);
        Assert.EndsWith("&or=a%2Fb", EhUrls.ArchiveRequest(EhSite.EHentai, 42, "abc", direct.Or));
        var form = EhClient.ArchiveFields(direct);
        Assert.Equal("org", form["dltype"]);
        Assert.Equal("Download Original Archive", form["dlcheck"]);
        Assert.False(form.ContainsKey("hathdl_xres"));
        var hath = page.Options[1];
        Assert.False(hath.IsDirect);
        Assert.Equal("Free", hath.Cost);
        Assert.Equal("8 MiB", page.Options[2].Size);
        Assert.Equal("org", Assert.Single(EhClient.ArchiveFields(hath)).Value);
        Assert.DoesNotContain("&or=", EhUrls.ArchiveRequest(EhSite.ExHentai, 42, "abc", hath.Or));
        Assert.Equal("https://exhentai.org/dl/42", EhParser.ParseArchiveResult(
            """<a href="/dl/42">Click Here To Start Downloading</a>""", EhSite.ExHentai, true).DownloadUrl);
        Assert.False(EhParser.ParseArchiveResult("""<a href="file:///bad.zip">x</a>""", EhSite.EHentai, true).Success);
    }

    [Fact]
    public void ListUsesSiteColorAndDoesNotInferTagsFromTitles()
    {
        var list = EhParser.ParseGalleryList("""
            <table><tr><td><div id="posted_42" style="background-color:rgba(240,0,0,0.2)">today</div>
            <a href="/g/42/abc/"><div class="glink">Alice</div></a></td></tr></table>
            """, EhSite.ExHentai, 0);
        var item = Assert.Single(list.Items);
        Assert.True(item.IsCloudFavorite);
        Assert.Equal(EhSite.ExHentai, item.Site);
        bool Visible(string text, FilterTarget target = FilterTarget.Tag, bool include = false) =>
            EhFilter.IsVisible(item, [new FilterRule { Text = text, Target = target, Include = include }]);
        Assert.True(Visible("alice"));
        Assert.False(Visible("alice", include: true));
        Assert.False(Visible("ali", FilterTarget.Title));
        item.Uploader = "Alice";
        Assert.True(Visible("ali", FilterTarget.Uploader));
        Assert.False(Visible("alice", FilterTarget.Uploader));
        item.Tags.Add("artist:alice");
        Assert.True(Visible("artist:ali"));
        Assert.True(Visible("ali"));
        Assert.False(Visible("alice"));
        Assert.False(Visible("artist:"));
        Assert.False(Visible("artist:Alice"));
        Assert.True(Visible("group:alice"));
    }
}
