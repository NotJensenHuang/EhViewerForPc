using System.Text.Json;
using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaOcrParallelTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ParallelDialogueKeepsBothSidesAndManualControl(bool vertical, bool reverse)
    {
        var page = Arrange(vertical, reverse, "出発…", "（出發…）");
        Assert.Equal(4, page.Regions.Count);
        Assert.Equal([1, 2, 3, 4], page.Regions.SelectMany(r => r.SourceRegionIds).Order());
        Assert.All(page.Regions, region => Assert.Equal((vertical ? 20 : 92, vertical ? 92 : 20), (region.Width, region.Height)));
        var auto = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        Assert.All(auto.Regions, region =>
        {
            bool chinese = region.SourceRegionIds[0] is 2 or 4;
            Assert.Equal(chinese, region.SkippedByLanguage);
            Assert.Equal(chinese ? MangaParallelText.Chinese : MangaParallelText.Japanese, region.ParallelText);
        });
        var manual = MangaTranslationWorker.BuildResponse(page, text => text + "译");
        Assert.All(manual.Regions, region => Assert.NotEmpty(region.TranslatedText));
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(manual,
            MangaTranslationJsonContext.Default.MangaTranslationResponse), MangaTranslationJsonContext.Default.MangaTranslationResponse)!;
        foreach (bool sourceOnly in new[] { true, false })
        {
            var summary = MangaTranslationWorker.BuildPageSummary(restored, sourceOnly);
            Assert.Contains("出発…", summary);
            Assert.DoesNotContain("出發…", summary);
            Assert.DoesNotContain("你準備好了嗎", summary);
        }
    }

    [Theory]
    [InlineData("え？", "(咦？)")]
    [InlineData("ン…", "(嗯…)")]
    [InlineData("はい…先生", "是的…老師")]
    public void ShortResponsesInParallelBubbleStaySeparate(string source, string chinese)
    {
        var page = Arrange(true, false, source, chinese);
        var result = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        Assert.Equal(source + "译", result.Regions.Single(r => r.SourceText == source).TranslatedText);
        Assert.True(result.Regions.Single(r => r.SourceText == chinese).SkippedByLanguage);
    }

    [Theory]
    [InlineData("出発", "（東京）", "（你準備好了嗎）", 0, 2)]
    [InlineData("東京…", "（東京…）", "（你準備好了嗎）", 0, 2)]
    [InlineData("出発…", "（出發…）", "（汉化组出品）", 0, 2)]
    [InlineData("出発…", "（出發…）", "（爱丽丝）", 0, 2)]
    [InlineData("出発…", "（出發…）", "（你準備好了嗎）", 0, 3)]
    [InlineData("出発…", "（出發…）", "（你準備好了嗎）", 62, 2)]
    public void WeakOrUnrelatedPairsAreNotInferredFromPosition(string first, string second, string anchor, int shift, int bubble)
    {
        var page = Arrange(true, false, first, second, anchor, shift, bubble);
        Assert.DoesNotContain(page.Regions, r => r.SourceRegionIds.Contains(4) && r.ParallelText != MangaParallelText.None);
    }

    [Theory]
    [InlineData("（受付終了）")]
    [InlineData("（準備完了）")]
    [InlineData("（準備完了？）")]
    [InlineData("（東京駅）")]
    public void AParenthesisIsNotProofOfTranslation(string caption)
    {
        var page = Arrange(true, false, "え？", caption);
        var auto = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        var region = Assert.Single(auto.Regions, r => r.SourceRegionIds.Contains(4));
        Assert.Equal(MangaParallelText.None, region.ParallelText);
        Assert.False(region.SkippedByLanguage);
        Assert.Contains(caption, region.TranslatedText);
    }

    [Theory]
    [InlineData("彼の質問は「你好嗎」")]
    [InlineData("質問は『你好吗？』")]
    [InlineData("彼の返事は“你呢”！")]
    public void ChineseQuotesDoNotHideTheJapaneseSentence(string source)
    {
        var page = new MangaOcrResult(240, 200,
            [new(10, 5, 26, 140, "你吃飯了嗎？"), new(64, 5, 26, 140, "我們走吧"), new(118, 5, 26, 140, source)]);
        var auto = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        Assert.Equal(source + "译", auto.Regions[2].TranslatedText);
        Assert.Equal(source, MangaTranslationWorker.BuildPageSummary(auto, true).Trim());
        Assert.True(MangaTranslationSource.ShouldPrepare(source));
    }

    [Fact]
    public void ParallelAnswersAndIndependentChineseBubblesUseSeparateEvidence()
    {
        var parallel = Arrange(true, false, "え？", "(咦？)");
        var page = parallel with
        {
            Regions = [.. parallel.Regions, new(145, 10, 26, 100, "謝謝"), new(185, 10, 26, 100, "對不起"),
                new(225, 10, 26, 100, "早上好！"), new(265, 10, 26, 100, "ドキドキ")],
        };
        var auto = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        Assert.Equal("え？译", auto.Regions.Single(r => r.SourceText == "え？").TranslatedText);
        Assert.All(auto.Regions.Skip(4), region => Assert.True(region.SkippedByLanguage));
        var manual = MangaTranslationWorker.BuildResponse(page, text => text + "译");
        Assert.All(manual.Regions, region => Assert.NotEmpty(region.TranslatedText));
        Assert.DoesNotContain("早上好", MangaTranslationWorker.BuildPageSummary(manual, true));
    }

    [Fact]
    public void BilingualPairsAloneDoNotTurnAnIndependentJapaneseTitleIntoChinese()
    {
        var parallel = Arrange(true, false, "え？", "(咦？)");
        var page = parallel with { Regions = [.. parallel.Regions, new(145, 10, 26, 100, "東京駅")] };
        var auto = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        Assert.Equal("東京駅译", auto.Regions[^1].TranslatedText);
    }

    [Fact]
    public void EmbeddedMisreadKanaDoNotOverrideAChineseSentenceButJapaneseEndingsSurvive()
    {
        var page = new MangaOcrResult(360, 200,
        [
            new(10, 5, 26, 140, "你怎麼來了？"),
            new(64, 5, 26, 140, "我們走吧"),
            new(118, 5, 26, 140, "其實我已經看あいうあ很多次嘛～"),
            new(170, 5, 26, 140, "本当に大丈夫だ！"),
            new(210, 5, 26, 140, "你好って何？"),
        ]);
        var result = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        Assert.True(result.Regions[2].SkippedByLanguage);
        Assert.False(result.Regions[3].SkippedByLanguage);
        Assert.False(result.Regions[4].SkippedByLanguage);
    }

    private static MangaOcrResult Arrange(bool vertical, bool reverse, string first, string second,
        string anchor = "（你準備好了嗎）", int shift = 0, int bubble = 2)
    {
        const int size = 320;
        byte[] pixels = new byte[size * size * 4];
        Array.Fill(pixels, (byte)255);
        MangaOcrRegion Line(int id, int y, string text, int group)
        {
            int x = ((id % 2 == 1) ^ reverse) ? 100 : 78;
            return new MangaOcrRegion(vertical ? x : y, vertical ? y : size - x, vertical ? 20 : 92,
                vertical ? 92 : 20, text) { BubbleInstanceId = group, SourceRegionIds = [id] };
        }
        var lines = MangaOcr.ArrangeDialogue(
        [
            Line(1, 12, "もう準備できた？", 1), Line(2, 12, anchor, 1),
            Line(3, 145, first, 2), Line(4, 145 + shift, second, bubble)
        ], pixels, size, size, size * 4, TestContext.Current.CancellationToken);
        return new MangaOcrResult(size, size, lines);
    }
}
