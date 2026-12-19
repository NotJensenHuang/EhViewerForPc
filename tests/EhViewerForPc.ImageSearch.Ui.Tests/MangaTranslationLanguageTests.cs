using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaTranslationLanguageTests
{
    [Fact]
    public void TraditionalDialogueAndIndependentShortLineSuppressResidualSoundsWithoutLosingReviewData()
    {
        var page = Page("還沒到啊！", "前輩", "嗯", "ドキドキ", "ガタッ", "ッ", "あ", "雨停了あ嗎", "……");
        var result = MangaTranslationWorker.BuildResponse(page, _ => throw new InvalidOperationException(), automatic: true);

        Assert.Equal(page.Regions.Count, result.Regions.Length);
        for (int i = 0; i < result.Regions.Length; i++)
        {
            var region = result.Regions[i];
            Assert.True(region.SkippedByLanguage);
            Assert.Equal(page.Regions[i].Text, region.SourceText);
            Assert.Equal(page.Regions[i].X, region.X);
            Assert.Equal(page.Regions[i].SourceRegionIds, region.SourceRegionIds);
            Assert.Empty(region.TranslatedText);
            Assert.Null(region.RejectedOutput);
        }
        Assert.Equal(MangaTranslationRegionReview.AlreadyChinese, result.Regions[1].Review);
        Assert.Equal(MangaTranslationRegionReview.NonJapanese, result.Regions[3].Review);
        Assert.Empty(MangaTranslationWorker.BuildPageSummary(result, true));
        Assert.Empty(MangaTranslationWorker.BuildPageSummary(result, false));
    }

    [Theory]
    [InlineData("ここはどこ？")]
    [InlineData("今の天気は？")]
    [InlineData("今の天気")]
    [InlineData("カレーは？")]
    [InlineData("はいはい")]
    [InlineData("何だ？")]
    [InlineData("大丈夫だ！")]
    [InlineData("本当だよ！")]
    [InlineData("行く！")]
    [InlineData("はい")]
    [InlineData("うん")]
    [InlineData("いい")]
    [InlineData("你好って何？")]
    [InlineData("駅まで行こう")]
    public void JapaneseRepliesAndQuestionsSurviveChineseContext(string dialogue)
    {
        var page = Page("我们回家吧！", "入口", dialogue, "ゴゴゴ", "你说呢？");
        var result = MangaTranslationWorker.BuildResponse(page, null, translateInContext: (source, index, reviewed) =>
        {
            Assert.Equal(2, index);
            Assert.Equal(dialogue, source);
            foreach (bool sourceOnly in new[] { false, true })
            {
                var (reference, sources) = MangaTranslationWorker.GetPageContext(page.Regions, index,
                    reviewed, "", sourceOnly, null, automatic: true);
                Assert.Empty(reference);
                Assert.Equal(MangaTranslationContextSources.None, sources);
            }
            return "已翻译";
        }, automatic: true);

        Assert.Equal("已翻译", result.Regions[2].TranslatedText);
        Assert.Equal(4, result.Regions.Count(static region => region.SkippedByLanguage));
        Assert.Equal(dialogue, MangaTranslationWorker.BuildPageSummary(result, true).Trim());
        Assert.Equal(dialogue + " → 已翻译", MangaTranslationWorker.BuildPageSummary(result, false).Trim());
    }

    [Fact]
    public void TwoIndependentChinesePhrasesSupportAmbiguousShortLines()
    {
        var result = MangaTranslationWorker.BuildResponse(Page("謝謝", "對不起", "前輩", "ドキドキ"),
            _ => throw new InvalidOperationException(), automatic: true);
        Assert.All(result.Regions, region => Assert.True(region.SkippedByLanguage));
        Assert.Equal(MangaTranslationRegionReview.NonJapanese, result.Regions[3].Review);
    }

    [Fact]
    public void PureChineseTimeExpressionsArePreservedBesideIndependentJapaneseSpeech()
    {
        var page = Page("今天几点出发？", "你准备好了吗？", "今天早上八点。", "早上好！", "行ってきます！", "ドンドン");
        for (int i = 0; i < 5; i++)
            page.Observations[i] = page.Observations[i] with { BubbleInstanceId = i + 1 };
        var translated = new List<string>();
        var result = MangaTranslationWorker.BuildResponse(page, text =>
        {
            translated.Add(text);
            return "我出门了！";
        }, automatic: true);
        Assert.Equal(["行ってきます！"], translated);
        Assert.All(result.Regions.Take(4), region => Assert.Equal(MangaTranslationRegionReview.AlreadyChinese, region.Review));
        Assert.Equal(MangaTranslationRegionReview.NonJapanese, result.Regions[^1].Review);
        Assert.Equal("行ってきます！", MangaTranslationWorker.BuildPageSummary(result, true).Trim());
    }

    [Theory]
    [InlineData("明天幾點出門？", true)]
    [InlineData("中午１２點。", true)]
    [InlineData("昨天下午三点半", true)]
    [InlineData("早上八点だよ", false)]
    [InlineData("八点", false)]
    [InlineData("幾点", false)]
    [InlineData("合計十二点", false)]
    [InlineData("午前八時", false)]
    [InlineData("今朝は何時？", false)]
    public void AScoreOrNumberAloneIsNotAChineseTimeExpression(string text, bool chinese) =>
        Assert.Equal(chinese, MangaTranslationSource.Classify(text) == MangaTranslationRegionReview.AlreadyChinese);

    [Theory]
    [InlineData("アリガトウ", true)]
    [InlineData("オハヨウ！", true)]
    [InlineData("アリガトウゴザイマス", true)]
    [InlineData("ドンドン", false)]
    [InlineData("ガシャーン！", false)]
    [InlineData("ズズズズズズズ", false)]
    [InlineData("ドキドキドキ", false)]
    public void BubbleSpeechUsesDistinctFullKanaInsteadOfCountingLongOrRepeatedSounds(string text, bool keep)
    {
        var page = Page("謝謝", "對不起", text);
        page.Observations[2] = page.Observations[2] with { BubbleInstanceId = 3 };
        var result = MangaTranslationWorker.BuildResponse(page, _ => "好的", automatic: true);
        Assert.Equal(keep, !result.Regions[2].SkippedByLanguage);
        Assert.Equal(keep ? text : "", MangaTranslationWorker.BuildPageSummary(result, true).Trim());
    }

    [Fact]
    public void IndependentTraditionalQuestionsAndPerfectiveClausesSupportShortLines()
    {
        var result = MangaTranslationWorker.BuildResponse(Page("誰拿走了？", "來了！", "昨天", "不"),
            _ => throw new InvalidOperationException(), automatic: true);
        Assert.All(result.Regions, region => Assert.Equal(MangaTranslationRegionReview.AlreadyChinese, region.Review));
    }

    [Fact]
    public void ManualTranslationBypassesTheGateButDoesNotPolluteAutomaticSummary()
    {
        var page = Page("那是誰啊", "我沒有", "明天", "ドキドキ", "どこ？");
        var result = MangaTranslationWorker.BuildResponse(page, source => source + "译");
        Assert.All(result.Regions, region => Assert.False(region.SkippedByLanguage));
        Assert.Equal("どこ？", MangaTranslationWorker.BuildPageSummary(result, true).Trim());
        Assert.Equal("どこ？ → どこ？译", MangaTranslationWorker.BuildPageSummary(result, false).Trim());
    }

    [Fact]
    public void BubbleCanSupportShortKatakanaDialogueButDoesNotByItselfProveJapaneseSpeech()
    {
        var page = Page("你們在哪裡？", "我沒事", "ハイ", "ドキドキ", "ガタンッ！", "ゴ", "ハイ");
        foreach (int i in new[] { 2, 3, 4, 5 })
            page.Observations[i] = page.Observations[i] with { BubbleInstanceId = i };
        var result = MangaTranslationWorker.BuildResponse(page, _ => "是的", automatic: true);
        Assert.Equal("是的", result.Regions[2].TranslatedText);
        Assert.Equal(6, result.Regions.Count(static region => region.SkippedByLanguage));
        Assert.Equal("ハイ", MangaTranslationWorker.BuildPageSummary(result, true).Trim());
    }

    [Theory]
    [InlineData("汉化组")]
    [InlineData("漫畫翻譯組")]
    [InlineData("欢迎你来参加活动！")]
    [InlineData("你說什麼？")]
    [InlineData("啊")]
    public void OneChineseFragmentCannotOverrideJapaneseDialogue(string fragment)
    {
        var page = Page(fragment, "東京駅", "戻ってきたよ", "あ", "ドキドキ", "王");
        var result = MangaTranslationWorker.BuildResponse(page, text => text + "译", automatic: true);
        Assert.True(result.Regions[0].SkippedByLanguage);
        Assert.All(result.Regions.Skip(1), region => Assert.False(region.SkippedByLanguage));
    }

    [Theory]
    [InlineData("汉化组出品", "入口")]
    [InlineData("你来了吗", "你来了吗")]
    [InlineData("謝謝", "謝謝")]
    [InlineData("謝謝", "翻譯組")]
    [InlineData("愛麗絲", "謝謝")]
    [InlineData("誰", "入口")]
    [InlineData("我愛羅", "了解")]
    [InlineData("不在通知", "東京都在住")]
    [InlineData("受付終了", "準備完了")]
    [InlineData("到着完了", "誰")]
    [InlineData("承知しました", "完了")]
    [InlineData("啊啊啊啊！", "哦哦～")]
    public void UnconfirmedOrRepeatedTextCannotDecideThePage(string first, string second)
    {
        var result = MangaTranslationWorker.BuildResponse(Page(first, second, "今", "あ"), text => text + "译", automatic: true);
        Assert.False(result.Regions[2].SkippedByLanguage);
        Assert.False(result.Regions[3].SkippedByLanguage);
    }

    [Theory]
    [InlineData("中文", false)]
    [InlineData("回家吧", false)]
    [InlineData("ドキドキ", false)]
    [InlineData("ガタン", false)]
    [InlineData("っ", false)]
    [InlineData("こんにちは", true)]
    [InlineData("待って！", true)]
    public void DeferredPreparationWaitsForEvidenceOfJapaneseDialogue(string text, bool expected) =>
        Assert.Equal(expected, MangaTranslationSource.ShouldPrepare(text));

    private static MangaOcrResult Page(params string[] lines) => new(lines.Length * 40, 200,
        lines.Select((text, i) => new MangaOcrRegion(40 * i, 5, 30, 150, text) { SourceRegionIds = [i + 1] }).ToArray())
    {
        Observations = lines.Select((text, i) => new MangaOcrObservation(i + 1, [], 0.95f, text, MangaOcrDirection.Vertical,
            MangaOcrReview.None)).ToArray(),
    };
}
