using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaOcrSoundEffectTests
{
    [Theory]
    [InlineData("ガタンッ！", true)]
    [InlineData("ｶﾞﾀﾝｯ!", true)]
    [InlineData("がたがた", true)]
    [InlineData("ゴゴゴゴ", true)]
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
