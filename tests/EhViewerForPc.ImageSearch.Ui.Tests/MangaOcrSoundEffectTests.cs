using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaOcrSoundEffectTests
{
    [Theory]
    [InlineData("ガタンッ！", true)]
    [InlineData("ｶﾞﾀﾝｯ!", true)]
    [InlineData("がたがた", true)]
    [InlineData("ゴゴゴゴ", true)]
    [InlineData("パァン!!", true)]
    [InlineData("パァーン！！", true)]
    [InlineData("ﾊﾟｧｰﾝ!", true)]
    [InlineData("ぱぁんっ！", true)]
    [InlineData("ドカァーン！", true)]
    [InlineData("ズガァン！", true)]
    [InlineData("パン！", false)]
    [InlineData("パン屋！", false)]
    [InlineData("バーン！", false)]
    [InlineData("はい！", false)]
    [InlineData("パァンと鳴った。", false)]
    [InlineData("パァーン？", false)]
    [InlineData("「パァーン！」", false)]
    [InlineData("ガタンッと音がした。", false)]
    [InlineData("「ガタンッ！」", false)]
    [InlineData("バタンッ？", false)]
    [InlineData("ドキッ", false)]
    [InlineData("ギャッ！", false)]
    [InlineData("タカシ", false)]
    [InlineData("カタカナ", false)]
    [InlineData("本当？", false)]
    [InlineData("！！", false)]
    public void RecognizesOnlyCompleteUnambiguousSoundSpellings(string source, bool expected)
    {
        Assert.Equal(expected, MangaOcr.IsClearSoundEffect(source));
    }

    [Fact]
    public void RemovesOnlyIsolatedSoundAndKeepsItsOriginalForTheResponse()
    {
        const int width = 490, height = 256;
        byte[] pixels = Background(width, height);
        var regions = new List<MangaOcrRegion>
        {
            Region(1, 30, 35, "ガタンッ！"),
            Region(2, 260, 35, "ガタンッ！"),
            Region(3, 30, 120, "ガタンと音がした。"),
            Region(4, 260, 120, "パリンッ！"),
            Region(5, 30, 200, "バタンッ！"),
            Region(6, 83, 200, "これはあの…"),
        };
        MangaOcrObservation[] observations = regions.Select(Observe).ToArray();
        MangaOcrDetection[] detections = observations.Select(o => new MangaOcrDetection(o.Id, o.Polygon, 0.9f)).ToArray();
        var evidence = new MangaOcr.BubbleRegionEvidence[]
        {
            new(null, true), new(1, false), new(null, true), new(null, false), new(null, true), new(null, true),
        };
        CancellationToken token = TestContext.Current.CancellationToken;

        MangaOcr.ApplyBubbleObservations(pixels, width, height, width * 4, regions, observations, detections, evidence, token);
        MangaOcrObservation skipped = Assert.Single(observations, static o => o.IsOutsideBubbleSoundEffect);
        Assert.Equal((1, "ガタンッ！", false), (skipped.Id, skipped.Text, skipped.RequiresReview));
        Assert.Equal(1, observations[1].BubbleInstanceId);
        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, regions.Select(r => Assert.Single(r.SourceRegionIds)));

        var result = new MangaOcrResult(width, height, regions) { Observations = observations, RawDetections = detections };
        var translated = new List<string>();
        MangaTranslationResponse response = MangaTranslationWorker.BuildResponse(result, source =>
        {
            translated.Add(source);
            return "测试翻译" + translated.Count;
        });
        Assert.Equal(5, translated.Count);
        Assert.Single(translated, static text => text == "ガタンッ！");
        Assert.DoesNotContain(response.Regions, region => region.SourceRegionIds.Contains(skipped.Id));
        Assert.Equal(skipped, response.OcrObservations[0]);
    }

    [Fact]
    public void ClosedPaperMergedDetectionsAndReviewWithholdSoundFiltering()
    {
        const int width = 480, height = 220;
        byte[] pixels = Background(width, height);
        for (int y = 20; y < 80; y++)
            for (int x = 20; x < 118; x++)
                pixels.AsSpan((y * width + x) * 4, 4).Fill(255);
        var regions = new List<MangaOcrRegion>
        {
            Region(1, 40, 40, "ガタンッ！"),
            Region(2, 170, 30, "ガタンッ！"),
            Region(3, 320, 35, "ガタンッ！"),
        };
        var observations = new[]
        {
            Observe(regions[0]),
            Observe(regions[1]) with { OriginalDetectionIds = [2, 4] },
            Observe(regions[2]) with { Review = MangaOcrReview.Truncated },
        };
        MangaOcrDetection[] detections = observations.Select(o => new MangaOcrDetection(o.Id, o.Polygon, 0.9f)).ToArray();
        MangaOcr.BubbleRegionEvidence[] evidence = [new(null, true), new(null, true), new(null, true)];

        MangaOcr.ApplyBubbleObservations(pixels, width, height, width * 4, regions, observations, detections, evidence,
            TestContext.Current.CancellationToken);

        Assert.Equal(3, regions.Count);
        Assert.DoesNotContain(observations, static o => o.IsOutsideBubbleSoundEffect);
    }

    [Fact]
    public void APageOfConfirmedSoundEffectsNeedsNoTranslation()
    {
        const int width = 220, height = 140;
        byte[] pixels = Background(width, height);
        var regions = new List<MangaOcrRegion> { Region(1, 45, 42, "ガタンッ！") };
        var observations = new[] { Observe(regions[0]) };
        var detections = new[] { new MangaOcrDetection(1, observations[0].Polygon, 0.9f) };
        MangaOcr.ApplyBubbleObservations(pixels, width, height, width * 4, regions, observations, detections,
            [new(null, true)], TestContext.Current.CancellationToken);

        var ocr = new MangaOcrResult(width, height, regions) { Observations = observations, RawDetections = detections };
        MangaTranslationResponse response = MangaTranslationWorker.BuildResponse(ocr,
            _ => throw new InvalidOperationException("泡外音效进入了译者。"));

        Assert.Empty(response.Regions);
        MangaOcrObservation skipped = Assert.Single(response.OcrObservations);
        Assert.True(skipped.IsOutsideBubbleSoundEffect);
        Assert.Equal("ガタンッ！", skipped.Text);
    }

    [Theory]
    [InlineData("パァーン!!", 1, "无气泡模型", true)]
    [InlineData("パァーン!!", 2, "无气泡模型", true)]
    [InlineData("ズガァン！", 1, "无气泡模型", true)]
    [InlineData("パァーン!!", 1, "可信气泡", false)]
    [InlineData("パァーン!!", 1, "疑似气泡", false)]
    [InlineData("パァーン!!", 1, "闭合纸底", false)]
    [InlineData("パァーン!!", 1, "均匀背景", false)]
    [InlineData("パァーン!!", 1, "紧邻对白", false)]
    [InlineData("パァーン!!", 1, "横排", false)]
    [InlineData("パァーン!!", 1, "正常字号", false)]
    [InlineData("パァーン!!", 1, "识别待核对", false)]
    [InlineData("はい！", 1, "无气泡模型", false)]
    [InlineData("いっ！", 1, "无气泡模型", false)]
    [InlineData("パン屋", 1, "无气泡模型", false)]
    public void LargeLetteringAloneDoesNotEstablishAnOutsideSound(
        string source, int scale, string setting, bool expectedSkip)
    {
        int width = 400 * scale, height = 480 * scale;
        byte[] pixels = Background(width, height);
        if (setting != "均匀背景")
        {
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                byte gray = ((x / (22 * scale) + y / (15 * scale)) & 1) == 0 ? (byte)91 : (byte)169;
                if (setting == "闭合纸底" && x >= 72 && x < 350 && y >= 97 && y < 278) gray = 255;
                pixels.AsSpan((y * width + x) * 4, 3).Fill(gray);
            }
        }

        MangaOcrPoint[] polygon = setting switch
        {
            "横排" => [new(90, 120), new(329, 120), new(329, 184), new(90, 184)],
            "正常字号" => [new(118, 120), new(189, 143), new(178, 175), new(107, 152)],
            _ => [new(118, 120), new(329, 190), new(301, 254), new(90, 184)],
        };
        polygon = polygon.Select(p => new MangaOcrPoint(p.X * scale, p.Y * scale)).ToArray();
        int left = (int)polygon.Min(p => p.X), top = (int)polygon.Min(p => p.Y);
        int right = (int)polygon.Max(p => p.X), bottom = (int)polygon.Max(p => p.Y);
        var regions = new List<MangaOcrRegion>
        {
            new(left, top, right - left + 1, bottom - top + 1, source) { SourceRegionIds = [1] },
        };
        if (setting == "紧邻对白") regions.Add(Region(2, 343, 181, "本当？"));
        MangaOcrObservation[] observations = regions.Select(Observe).ToArray();
        observations[0] = observations[0] with
        {
            Polygon = polygon,
            Review = setting == "识别待核对" ? MangaOcrReview.Truncated : MangaOcrReview.None,
        };
        MangaOcrDetection[] detections = observations.Select(o => new MangaOcrDetection(o.Id, o.Polygon, 0.9f)).ToArray();
        MangaOcr.BubbleRegionEvidence[] evidence = setting switch
        {
            "可信气泡" => [new(1, false)],
            "疑似气泡" => [new(null, false, PossibleBubble: true)],
            _ => [],
        };
        MangaOcr.ApplyBubbleObservations(pixels, width, height, width * 4, regions, observations, detections, evidence,
            TestContext.Current.CancellationToken);

        Assert.Equal(expectedSkip, observations[0].IsOutsideBubbleSoundEffect);
        Assert.Equal(!expectedSkip, regions.Exists(region => region.SourceRegionIds.Contains(1)));
        Assert.Equal(source, observations[0].Text);
        if (setting == "可信气泡") Assert.Equal(1, observations[0].BubbleInstanceId);
    }

    private static MangaOcrRegion Region(int id, int x, int y, string sound) =>
        new(x, y, 44, 20, sound) { SourceRegionIds = [id] };

    private static MangaOcrObservation Observe(MangaOcrRegion region)
    {
        var (x, y) = (region.X, region.Y);
        return new MangaOcrObservation(region.SourceRegionIds[0],
            [new(x, y), new(x + 43, y), new(x + 43, y + 19), new(x, y + 19)],
            0.9f, region.Text, MangaOcrDirection.Horizontal, MangaOcrReview.None)
        { OriginalDetectionIds = region.SourceRegionIds };
    }

    private static byte[] Background(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        pixels.AsSpan().Fill(106);
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return pixels;
    }
}
