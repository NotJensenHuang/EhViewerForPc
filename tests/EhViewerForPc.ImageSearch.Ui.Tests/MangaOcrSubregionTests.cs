using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaOcrSubregionTests
{
    private static IReadOnlyList<MangaOcrRegion> Arrange(params MangaOcrRegion[] regions)
    {
        const int size = 360;
        byte[] pixels = new byte[size * size * 4];
        pixels.AsSpan().Fill(255);
        return MangaOcr.ArrangeDialogue([.. regions], pixels, size, size, size * 4,
            TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FuriganaBelongsToMainTextButKeepsItsOwnMask(bool vertical)
    {
        var main = vertical
            ? new MangaOcrRegion(200, 50, 27, 199, "友達と遊びたい")
            : new MangaOcrRegion(30, 50, 272, 24, "東京駅までお願いします");
        var ruby = vertical
            ? new MangaOcrRegion(231, 48, 13, 56, "ともだち")
            : new MangaOcrRegion(30, 35, 70, 13, "とうきょうえき");

        var combined = Assert.Single(Arrange(ruby with { SourceRegionIds = [1] }, main with { SourceRegionIds = [2] }));

        Assert.Equal(main.Text, combined.Text);
        Assert.Equal(new[] { 2, 1 }, combined.SourceRegionIds);
        Assert.Equal(vertical ? (200, 48, 44, 201) : (30, 35, 272, 39),
            (combined.X, combined.Y, combined.Width, combined.Height));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultipleReadingsUseTheUnexpandedLine(bool vertical)
    {
        const string text = "株式会社東京支店社員";
        var main = vertical ? new MangaOcrRegion(60, 50, 20, 200, text) : new MangaOcrRegion(50, 60, 200, 20, text);
        var first = vertical ? new MangaOcrRegion(80, 50, 10, 80, "かぶしきがいしゃ") : new MangaOcrRegion(50, 50, 80, 10, "かぶしきがいしゃ");
        var second = vertical ? new MangaOcrRegion(80, 130, 10, 40, "とうきょう") : new MangaOcrRegion(130, 50, 40, 10, "とうきょう");

        var combined = Assert.Single(Arrange(first with { SourceRegionIds = [1] }, main with { SourceRegionIds = [2] },
            second with { SourceRegionIds = [3] }));

        Assert.Equal(text, combined.Text);
        Assert.Equal(new[] { 2, 1, 3 }, combined.SourceRegionIds);
        Assert.Equal(vertical ? (60, 50, 30, 200) : (50, 50, 200, 30),
            (combined.X, combined.Y, combined.Width, combined.Height));
    }

    [Fact]
    public void AmbiguousReadingIsKeptWhenTwoLinesCouldOwnIt()
    {
        var first = new MangaOcrRegion(30, 50, 272, 24, "東京駅までお願いします");
        var second = new MangaOcrRegion(31, 50, 272, 24, "東京駅まで歩きましょう");
        var ruby = new MangaOcrRegion(30, 35, 70, 13, "とうきょうえき");

        var result = Arrange(first, second, ruby);

        Assert.Contains(result, region => region.Text == ruby.Text);
    }

    [Fact]
    public void ReadingOfANestedLineRetainsEveryObservationExactlyOnce()
    {
        var block = new MangaOcrRegion(10, 20, 310, 120, "見て株式会社東京支店社員ですよ") { SourceRegionIds = [1] };
        var line = new MangaOcrRegion(50, 60, 200, 20, "株式会社東京支店社員") { SourceRegionIds = [2] };
        var ruby = new MangaOcrRegion(130, 50, 40, 10, "とうきょう") { SourceRegionIds = [3] };

        var combined = Assert.Single(Arrange(ruby, block, line));

        Assert.Equal(block.Text, combined.Text);
        Assert.Equal(new[] { 1, 2, 3 }, combined.SourceRegionIds.Order());
    }

    [Theory]
    [InlineData("あしたもまた会いましょう", "とうきょうえき", 30, 35, 1)]
    [InlineData("東京駅までお願いします", "（とうきょう）", 30, 35, 1)]
    [InlineData("東京駅までお願いします", "とうきょうえき", 30, 35, 2)]
    [InlineData("東京駅までお願いします", "おはよう", 30, 16, 1)]
    [InlineData("東京駅までお願いします", "おはよう", 125, 35, 1)]
    [InlineData("東京駅までお願いします", "いや", 30, 35, 1)]
    public void UncertainSmallPrintIsKept(string text, string aside, int x, int y, int bubble)
    {
        var main = new MangaOcrRegion(30, 50, 272, 24, text) { BubbleInstanceId = 1 };
        var small = new MangaOcrRegion(x, y, 70, 13, aside) { BubbleInstanceId = bubble };
        var result = Arrange(main, small);
        Assert.Contains(result, region => region.Text == text);
        Assert.Contains(result, region => region.Text == aside);
    }

    [Theory]
    [InlineData("今夜は月が綺麗", true)]
    [InlineData("今夜は月が一緒に見よまだ間に合", true)]
    [InlineData("今夜は月が一緒に見よまだ間に合わない", false)]
    [InlineData("今夜は月が一緒に見ぬまだ間に合", false)]
    [InlineData("一", false)]
    [InlineData("不", false)]
    public void OnlyEntirelyRepeatedNestedTextIsFolded(string innerText, bool repeat)
    {
        var main = new MangaOcrRegion(50, 45, 132, 229, "今夜は月が綺麗一緒に見ようよまだ間に合うよ")
            { SourceRegionIds = [1] };
        var inner = new MangaOcrRegion(81, 56, 91, 136, innerText) { SourceRegionIds = [2] };

        var result = Arrange(main, inner);

        var kept = Assert.Single(result, region => region.Text == main.Text);
        Assert.Equal(repeat ? 1 : 2, result.Count);
        Assert.Equal(repeat ? new[] { 1, 2 } : new[] { 1 }, kept.SourceRegionIds);
        if (!repeat) Assert.Contains(result, region => region.Text == innerText);
    }

    [Theory]
    [InlineData(180, 1)]
    [InlineData(85, 2)]
    public void PartialOverlapAndDifferentBubblesDoNotSuppressRepeatedSpeech(int x, int bubble)
    {
        var main = new MangaOcrRegion(50, 45, 132, 229, "今夜は月が綺麗一緒に見ようよ") { BubbleInstanceId = 1 };
        var inner = new MangaOcrRegion(x, 70, 75, 112, "今夜は月が綺麗") { BubbleInstanceId = bubble };
        Assert.Equal(2, Arrange(main, inner).Count);
    }
}
