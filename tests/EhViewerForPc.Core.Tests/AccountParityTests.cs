using EhViewerForPc.Core.Online;

namespace EhViewerForPc.Core.Tests;

public sealed class AccountParityTests
{
    [Fact]
    public void DiagnosticStructureDropsTextFormValuesScriptsAndUnknownTags()
    {
        var report = EhClient.DescribeStructure("""
            <div id="gdd"><script>secret</script><input value="secret"><a href="secret">secret</a>
            <secret id="secret">secret</secret></div>
            """);
        Assert.Contains("div#gdd", report);
        Assert.Contains("input", report);
        Assert.DoesNotContain("secret", report);
    }

    [Fact]
    public void RecognizesResetPriceAndRequiresAnEnabledResetControl()
    {
        const string summary = """
            <div id=eventpane><b>Weekly event</b></div>
            <h2>Image Limits</h2>
            <p>You are currently at <strong>1,002</strong> towards your account limit of <strong>5,000</strong>.</p>
            <p>You can reset your image quota by spending <strong>1,234</strong> GP.</p>
            <p>3,000 GP and 100 Credits</p>
            """;
        var overview = EhParser.ParseOverview(summary);
        Assert.Equal(1002, overview.Limits?.Used);
        Assert.Equal(5000, overview.Limits?.Maximum);
        Assert.Equal(1234L, overview.ResetGp);
        Assert.Contains("3,000 GP", overview.Funds);
        Assert.False(overview.CanReset);
        Assert.Equal("Weekly event", overview.Event);
        Assert.Equal("Weekly event", EhParser.ParseGalleryList(summary, EhSite.EHentai, 0).SiteEvent);
        const string submit = "<input type=submit name=reset_imagelimit value='Reset Limit'>";
        Assert.True(EhParser.ParseOverview(summary + submit).CanReset);
        Assert.False(EhParser.ParseOverview(summary + submit.Replace("type=submit", "disabled type=submit")).CanReset);
    }

    [Fact]
    public void ProfileAndPreferencesIgnoreExternalAvatarsAndSecrets()
    {
        const string profile = "<div id=profilename><span>User</span></div><br><div><img src='/a.png'></div>";
        Assert.Equal("https://forums.e-hentai.org/a.png", EhParser.ParseForumProfile(profile).Avatar);
        Assert.Empty(EhParser.ParseForumProfile(profile.Replace("/a.png", "https://example.org/a.png")).Avatar);
        var result = EhParser.ReadSelectedOptions("""
            <select name="mode"><option selected>Default</option></select>
            <label><input type=radio checked name=width>1280</label><input type=hidden value=secret>
            """);
        Assert.Equal(["mode · Default", "width · 1280"], result);
    }

    [Fact]
    public void ThumbnailFixIsLimitedToMatchingHashesAndKnownHosts()
    {
        const string thumb = "https://exhentai.org/t/31/7a/317a01234567890_250.jpg";
        Assert.Equal("https://ehgt.org/31/7a/317a01234567890_300.jpg", EhUrls.AdjustThumbnail(thumb, 300, true));
        Assert.Equal(thumb, EhUrls.AdjustThumbnail(thumb, 0, false));
        foreach (string other in new[] { thumb.Replace("exhentai.org", "other.example"), thumb.Replace("317a", "1234") })
            Assert.Equal(other, EhUrls.AdjustThumbnail(other, 300, true));
    }
}
