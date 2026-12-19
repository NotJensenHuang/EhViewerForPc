using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EhViewerForPc.Controls;
using EhViewerForPc.Services;
using EhViewerForPc.ViewModels;
using SkiaSharp;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaTranslationOverlayTests
{
    [AvaloniaFact]
    public void SharedPaperKeepsBothColumnsBeforeBorrowingExtraHeight()
    {
        static MangaTranslationOverlayRegion Column(int y, int top)
        {
            var source = new Rect(120, y, 16, 100);
            return new MangaTranslationOverlayRegion(source, "春夏秋冬天")
            {
                SafeTextBounds = new Rect(116, top, 24, 122),
                SourceMasks = [new(source, Box(120, y, 16, 100))],
            };
        }

        var overlay = new MangaTranslationOverlay(480, 420, [Column(100, 98), Column(220, 200)]);
        using var page = Render(overlay, new Rect(0, 0, 240, 210),
            [new Rect(60, 50, 8, 50), new Rect(60, 110, 8, 50)], new Rect(58, 49, 12, 112));
        foreach (int top in new[] { 49, 105 })
        {
            Assert.Equal(SKColors.Navy, page.GetPixel(55, top + 26));
            for (int row = 0; row < 5; row++)
                Assert.True(CountCaptionInk(page, new PixelRect(58, top + 11 * row, 12, 11)) > 12);
        }
    }

    [AvaloniaFact]
    public void OnlyFittedHighContrastPaperCanUseTheLastReadableColumn()
    {
        var source = new Rect(120, 100, 16, 108);
        var region = new MangaTranslationOverlayRegion(source, "春夏秋冬天")
        {
            SafeTextBounds = new Rect(116, 98, 24, 112),
            SourceMasks = [new(source, Box(120, 100, 16, 108))],
            PaperRgb = 0xf0e8d5,
        };
        var overlay = new MangaTranslationOverlay(480, 420, [region]);
        var image = new Rect(0, 0, 240, 210);
        var paper = new Rect(58, 49, 12, 56);
        Rect[] masks = [new Rect(60, 50, 8, 54)];
        using var full = Render(overlay, image, masks, paper);
        for (int row = 0; row < 5; row++)
            Assert.True(CountCaptionInk(full, new PixelRect(58, 49 + 11 * row, 12, 11)) > 12);
        Assert.Equal(SKColors.Navy, full.GetPixel(55, 70));
        Assert.Contains(new SKColor(240, 232, 213), full.Pixels);
        // 同倍率裁切后必须重新排版，回到整页时也不能沿用上次外扩的标签。
        using var cropped = Render(overlay, image, masks, paper, new Rect(0, 0, 220, 200));
        Assert.True(CountCaptionInk(cropped, new PixelRect(34, 53, 23, 48)) > 5);
        using var rounded = Render(overlay, new Rect(0, -5.68e-14, 240, 210), masks, paper, image);
        Assert.Equal(SKColors.Navy, rounded.GetPixel(55, 70));
        Assert.True(CountCaptionInk(rounded, new PixelRect(58, 49, 12, 11)) > 12);
        using var panned = Render(overlay, new Rect(0, -0.25, 240, 210), masks, paper, image);
        Assert.True(CountCaptionInk(panned, new PixelRect(34, 53, 23, 48)) > 5);
        using var again = Render(overlay, image, masks, paper);
        Assert.True(full.GetPixelSpan().SequenceEqual(again.GetPixelSpan()));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0xf0e8d5, true)]
    [InlineData(0xffffff, false)]
    [InlineData(0xff0000, false)]
    [InlineData(-1, false)]
    public void OptionalPaperColorMustAgreeWithVerifiedBrightness(int? rgb, bool valid)
    {
        var region = new MangaTranslationRegion("source", "output", 10, 10, 20, 40)
        {
            Paper = new MangaOcrPaper(new(5, 5, 30, 50), 232) { Rgb = rgb },
        };
        Assert.Equal(valid, region.HasValidBubbleInterior(100, 100));
    }

    [Theory]
    [InlineData("甲乙丙丁戊己庚", 2, 4, "戊甲\n己乙\n庚丙\n　丁")]
    [InlineData("「明天，走吧！」", 2, 4, "走﹁\n吧明\n︕天\n﹂︐")]
    [InlineData("明天见，回家", 2, 4, "回明\n家天\n　见\n　︐")]
    [InlineData("甲乙……丙丁", 2, 3, null)]
    [InlineData("上午10点", 2, 4, null)]
    [InlineData("看DVD吧", 2, 4, null)]
    [InlineData("好\n再会", 2, 4, null)]
    public void ChineseColumnsReadFromRightToLeftAndKeepPunctuation(string text, int columns, int rows, string? expected)
    {
        Assert.Equal(expected, MangaTranslationOverlay.ArrangeColumns(text, columns, rows));
    }

    [AvaloniaFact]
    public void TallBubbleFitsTwoReadableColumnsAtPageScale()
    {
        var source = new Rect(124, 110, 28, 80);
        var paper = new Rect(112, 98, 52, 104);
        var region = new MangaTranslationOverlayRegion(source, "甲乙丙丁戊己庚辛")
        {
            SafeTextBounds = paper,
        };
        var overlay = new MangaTranslationOverlay(480, 420, [region]);
        var destination = new Rect(0, 0, 240, 210);
        using var actual = Render(overlay, destination, [new Rect(62, 55, 14, 40)], new Rect(56, 49, 26, 52));
        for (int row = 0; row < 4; row++)
        {
            Assert.True(CountInk(actual, new PixelRect(57, 51 + row * 12, 12, 12)) > 8);
            Assert.True(CountInk(actual, new PixelRect(69, 51 + row * 12, 12, 12)) > 8);
        }
        Assert.Equal(SKColors.Pink, actual.GetPixel(56, 49));
        Assert.Equal(SKColors.Navy, actual.GetPixel(84, 75));
    }

    [AvaloniaTheory]
    [InlineData(798)]
    [InlineData(540)]
    public void SmallFooterHeadingsUseLocalPaperWithoutCoveringTheIllustrationOrNotes(int width)
    {
        // 将一张含彩色插画、两栏小标题和两行未译说明的合成页脚缩到阅读器实际显示比例。
        using var original = new SKBitmap(1596, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        var gray = new SKColor(225, 225, 225);
        using (var canvas = new SKCanvas(original))
        using (var ink = new SKPaint { Color = SKColors.DarkOrange })
        {
            canvas.Clear(gray);
            canvas.DrawRect(54, 0, 1426, 122, ink);
            ink.Color = SKColors.Black;
            for (int x = 70; x < 302; x += 12) canvas.DrawRect(x, 184, 3, 14, ink);
            for (int x = 586; x < 1010; x += 12) canvas.DrawRect(x, 184, 3, 14, ink);
            ink.Color = SKColors.Gray;
            foreach (int y in new[] { 220, 246 })
            {
                canvas.DrawRect(70, y, 360, 12, ink);
                canvas.DrawRect(586, y, 850, 12, ink);
            }
        }

        var regions = MangaOcr.ArrangeDialogue(
            [new(70, 182, 232, 20, "すてきな一日"), new(586, 182, 424, 20, "明日の本を忘れないでください")],
            original.GetPixelSpan(), original.Width, original.Height, original.RowBytes, TestContext.Current.CancellationToken);
        var overlay = new MangaTranslationOverlay(original.Width, original.Height,
            regions.Select(r =>
            {
                var paper = Assert.IsType<MangaOcrPaper>(r.Paper);
                Assert.Equal(225, paper.Gray);
                Assert.InRange(paper.Bounds.Y, 122, 182);
                Assert.True(paper.Bounds.Y + paper.Bounds.Height <= 220);
                var b = paper.Bounds;
                var source = new Rect(r.X, r.Y, r.Width, r.Height);
                return new MangaTranslationOverlayRegion(source, r.X == 70 ? "美好的一天" : "请记得带明天要用的书。")
                {
                    SafeTextBounds = new Rect(b.X, b.Y, b.Width, b.Height),
                    PaperGray = paper.Gray,
                    PaperObstacles = paper.Obstacles,
                    SourceMasks = [new(source, Box(r.X, r.Y, r.Width, r.Height))],
                };
            }).ToArray())
        {
            ProtectedImageBounds = [new Rect(70, 220, 360, 38), new Rect(586, 220, 850, 38)],
        };
        using var encoded = original.Encode(SKEncodedImageFormat.Png, 100);
        using var sourceImage = new Bitmap(encoded.AsStream());
        double scale = width / 798d;
        var image = new Rect(0, 0, width, 180 * scale);
        using var bitmap = new RenderTargetBitmap(new PixelSize(width, (int)Math.Ceiling(image.Height)), new Vector(96, 96));
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            context.DrawImage(sourceImage, image);
            overlay.Draw(context, image, image);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        using SKBitmap result = SKBitmap.Decode(stream);
        SKColor At(int x, int y) => result.GetPixel((int)(x * scale), (int)(y * scale));
        foreach (int x in new[] { 41, 143, 299, 497 }) Assert.Equal(gray, At(x, 96));
        foreach (int x in new[] { 94, 400 })
        {
            Assert.Equal(SKColors.DarkOrange, At(x, 56));
            Assert.Equal(SKColors.Gray, At(x, 113));
            Assert.Equal(gray, At(x, 72));
            Assert.True(CountInk(result, new PixelRect((int)((x - 40) * scale), (int)(83 * scale),
                (int)(80 * scale), (int)(24 * scale))) > 45);
        }
    }

    [Fact]
    public void TranslationCanOnlyPaintTheSameStaticFileVersion()
    {
        var image = new ReaderTranslationImage("01.webp", 150, DateTime.UnixEpoch);
        var translation = new MangaTranslationOverlay(400, 300, []) { ImageSource = image };

        Assert.True(translation.Matches(image));
        Assert.False(translation.Matches(null));
        Assert.False(translation.Matches(image with { Path = "02.webp" }));
        Assert.False(translation.Matches(image with { Length = 160 }));
        Assert.False(translation.Matches(image with { ModifiedUtc = DateTime.UnixEpoch.AddSeconds(1) }));
        Assert.False(translation.Matches(image with { IsAnimated = true }));
    }

    [AvaloniaTheory]
    [InlineData(0.5, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    public void HugeShortReadingDoesNotPaintAFullSourceSizedBacking(double scale, bool hasBubble)
    {
        // 将故障对话框的比例化为单个合成来源，不依赖实际漫画或 OCR。
        var source = new Rect(8, 232, 200, 192);
        var dialogue = new Rect(9, 140, 46, 26);
        var image = new Rect(0, 0, 216 * scale, 440 * scale);
        var region = new MangaTranslationOverlayRegion(source, "是！")
        {
            SafeTextBounds = hasBubble ? new Rect(5, 230, 208, 198) : null,
        };
        var overlay = new MangaTranslationOverlay(216, 440, [region, new(dialogue, "大家！")]);

        using SKBitmap rendered = Render(overlay, image, [Scale(source), Scale(dialogue)], default);
        Assert.Equal(SKColors.Red, rendered.GetPixel((int)(18 * scale), (int)(250 * scale)));
        Assert.Equal(SKColors.Red, rendered.GetPixel((int)(198 * scale), (int)(410 * scale)));
        Assert.True(CountInk(rendered, new PixelRect(0, (int)(120 * scale), (int)(90 * scale), (int)(60 * scale))) > 20);
        if (hasBubble) Assert.True(CountInk(rendered, new PixelRect(8, 232, 200, 192)) > 10);

        Rect Scale(Rect rect) => new(rect.X * scale, rect.Y * scale, rect.Width * scale, rect.Height * scale);
    }

    [AvaloniaTheory]
    [InlineData(112, 0, 315)]
    [InlineData(270, 0, 300)]
    [InlineData(-105, -412, 750)]
    public void OversizedSourceInOnePanelCannotBlankTheFittedSpreadOrZoomedViewport(int x, int y, int width)
    {
        var viewport = new Rect(0, 0, 640, 480);
        const int pageWidth = 1000;
        const int pageHeight = 1500;
        double scale = (double)width / pageWidth;
        var image = new Rect(x, y, width, pageHeight * scale);
        var source = new Rect(84, 769, 828, 573);
        var screen = new Rect(image.X + source.X * scale, image.Y + source.Y * scale,
            source.Width * scale, source.Height * scale);
        Rect visibleSource = screen.Intersect(viewport);
        var overlay = new MangaTranslationOverlay(pageWidth, pageHeight, [new(source, "是！")]);

        using var bitmap = new RenderTargetBitmap(new PixelSize(640, 480), new Vector(96, 96));
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.Navy, viewport);
            context.FillRectangle(Brushes.Red, screen);
            overlay.Draw(context, image, viewport);
        }

        using var encoded = new MemoryStream();
        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        using SKBitmap actual = SKBitmap.Decode(encoded);
        Assert.Equal(SKColors.Red, actual.GetPixel((int)(visibleSource.Left + 8), (int)(visibleSource.Top + 7)));
        Assert.Equal(SKColors.Red, actual.GetPixel((int)(visibleSource.Right - 8), (int)(visibleSource.Bottom - 7)));
        Assert.Equal(SKColors.Navy, actual.GetPixel(8, 8));
    }

    [AvaloniaFact]
    public void TranslatedChineseInkFollowsZoomAndCoversOnlyTheClippedRegions()
    {
        // 图片相对视口放大并向上、向左移动，第一处译文仅剩左下部可见。
        var destination = new Rect(-160, -70, 800, 600);
        var viewport = new Rect(30, 20, 620, 490);
        var overlay = new MangaTranslationOverlay(400, 300,
        [
            new(new Rect(30, 20, 200, 70), "欢迎来到这里。今天也请多关照。"),
            new(new Rect(260, 45, 31, 180), "欢迎来到这里。今天也请多关照。"),
        ]);

        using var bitmap = new RenderTargetBitmap(new PixelSize(680, 530), new Vector(96, 96));
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.Navy, new Rect(new Size(680, 530)));
            using var clip = context.PushClip(viewport);
            context.FillRectangle(Brushes.Red, destination);
            overlay.Draw(context, destination, viewport);
        }

        using var encoded = new MemoryStream();
        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        using SKBitmap actual = SKBitmap.Decode(encoded);
        Assert.Equal(SKColors.Navy, actual.GetPixel(320, 10));
        Assert.Equal(SKColors.Red, actual.GetPixel(320, 40));
        Assert.Equal(SKColors.White, actual.GetPixel(35, 104));
        Assert.Equal(SKColors.White, actual.GetPixel(415, 372));
        Assert.Equal(SKColors.Red, actual.GetPixel(423, 190));
        Assert.True(CountInk(actual, new PixelRect(45, 25, 248, 80)) > 200);
        Assert.True(CountInk(actual, new PixelRect(363, 130, 56, 140)) > 200);
        Assert.Equal(0, CountInk(actual, new PixelRect(422, 25, 15, 350)));
        Assert.Equal(0, CountInk(actual, new PixelRect(363, 382, 56, 30)));
    }

    [AvaloniaFact]
    public void NarrowLongTranslationExpandsAtFitPageScaleAndReturnsInsideWhenZoomed()
    {
        var source = new Rect(90, 42, 26, 110);
        var image = new Rect(0, 0, 200, 150);
        var overlay = new MangaTranslationOverlay(400, 300,
            [new(source, "这是为了复现长译文被挤进窄竖列后看不清的情况。")]);

        using var bitmap = new RenderTargetBitmap(new PixelSize(200, 150), new Vector(96, 96));
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.Navy, image);
            context.FillRectangle(Brushes.Red, new Rect(45, 21, 13, 55));
            overlay.Draw(context, image, image);
        }

        using var encoded = new MemoryStream();
        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        using SKBitmap actual = SKBitmap.Decode(encoded);
        Assert.True(CountInk(actual, new PixelRect(13, 25, 31, 46)) > 50);
        Assert.Equal(SKColors.Navy, actual.GetPixel(2, 2));

        // 复用同一排版缓存放大，当前显示字号恢复到可读范围时可以重新绘制。
        var enlarged = new Rect(0, 0, 800, 600);
        using SKBitmap zoomed = Render(overlay, enlarged, [new Rect(180, 84, 52, 220)], default);
        Assert.Equal(SKColors.White, zoomed.GetPixel(182, 86));
        Assert.True(CountInk(zoomed, new PixelRect(181, 86, 49, 215)) > 200);
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", "这句话不必挤进原文的一列。")]
    [InlineData("zh-Hant", "這句話不用擠進原文的一列……！")]
    public void ClosedBubbleMakesCaptionReadableWithoutPaintingItsBackground(string language, string right)
    {
        var image = new Rect(0, 0, 330, 190);
        var rightSource = new Rect(261, 61, 22, 64);
        var rightInterior = new Rect(231, 46, 81, 95);
        var leftSource = new Rect(24, 66, 147, 58);
        var overlay = new MangaTranslationOverlay(330, 190,
        [
            new(leftSource, "你在这里等着。我马上回来。"),
            new MangaTranslationOverlayRegion(rightSource, right) { SafeTextBounds = rightInterior },
        ], language);

        using SKBitmap result = Render(overlay, image, [leftSource, rightSource], rightInterior);
        Assert.True(CountInk(result, new PixelRect(26, 68, 142, 53)) > 250);
        int outsideSourceInk = CountInk(result, new PixelRect(235, 50, 24, 85)) +
                               CountInk(result, new PixelRect(284, 50, 25, 85));
        Assert.True(outsideSourceInk > 70, $"源框外墨迹为 {outsideSourceInk} 像素。");
        Assert.True(CountInk(result, new PixelRect(235, 50, 74, 85)) > 300);
        Assert.Equal(SKColors.Pink, result.GetPixel(232, 48));
        Assert.Equal(SKColors.Navy, result.GetPixel(315, 95));
    }

    [AvaloniaFact]
    public void CandidateSpaceIsTrimmedAwayFromAnotherRegionsOriginal()
    {
        var image = new Rect(0, 0, 330, 190);
        var leftSource = new Rect(24, 66, 147, 58);
        var rightSource = new Rect(220, 61, 20, 64);
        var expanded = new Rect(150, 36, 141, 100);
        var overlay = new MangaTranslationOverlay(330, 190,
        [
            new(leftSource, "你在这里等着。我马上回来。"),
            new MangaTranslationOverlayRegion(rightSource, "这句话太长，需要在原文旁边找到余量。")
            {
                SafeTextBounds = expanded,
            },
        ]);

        using SKBitmap result = Render(overlay, image, [leftSource, rightSource], expanded);
        Assert.True(CountInk(result, new PixelRect(26, 68, 142, 53)) > 250);
        Assert.True(CountInk(result, new PixelRect(174, 2, 150, 186)) > 120);
    }

    [AvaloniaFact]
    public void TwoSmallRecognitionsCanShareTheSameBubble()
    {
        var image = new Rect(0, 0, 220, 150);
        var left = new Rect(62, 71, 7, 13);
        var right = new Rect(146, 71, 7, 13);
        var paper = new Rect(29, 33, 159, 88);
        var overlay = new MangaTranslationOverlay(220, 150,
        [
            new MangaTranslationOverlayRegion(left, "左边说话。") { SafeTextBounds = paper },
            new MangaTranslationOverlayRegion(right, "右边回答。") { SafeTextBounds = paper },
        ]);

        using SKBitmap result = Render(overlay, image, [left, right], paper);
        Assert.True(CountInk(result, new PixelRect(31, 34, 71, 87)) > 200);
        Assert.True(CountInk(result, new PixelRect(111, 34, 75, 87)) > 200);
        Assert.Equal(SKColors.Pink, result.GetPixel(30, 34));
        Assert.Equal(SKColors.Navy, result.GetPixel(22, 34));
    }

    [AvaloniaFact]
    public void RightEdgeCaptionsExpandLeftAndKeepNeighboringTranslationVisible()
    {
        var image = new Rect(0, 0, 240, 180);
        var viewport = new Rect(9, 5, 225, 172);
        var overlay = new MangaTranslationOverlay(400, 300,
        [
            new(new Rect(24, 39, 176, 61), "早上好，今天见。"),
            new(new Rect(367, 45, 24, 45), "右侧第一句话要往左排，避免被页缘截断。"),
            new(new Rect(373, 130, 22, 48), "右侧第二句话也需要完整显示。"),
        ]);
        using var bitmap = new RenderTargetBitmap(new PixelSize(240, 180), new Vector(96, 96));
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.Navy, image);
            overlay.Draw(context, image, viewport);
        }
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        using SKBitmap result = SKBitmap.Decode(encoded);

        Assert.True(CountInk(result, new PixelRect(16, 23, 100, 38)) > 100);
        Assert.True(CountInk(result, new PixelRect(165, 10, 53, 61)) > 100);
        Assert.True(CountInk(result, new PixelRect(165, 70, 53, 61)) > 100);
        Assert.Equal(SKColors.Navy, result.GetPixel(237, 25));
        Assert.Equal(SKColors.Navy, result.GetPixel(237, 90));
    }

    [AvaloniaFact]
    public void OutwardCaptionKeepsUntranslatedSourceVisible()
    {
        var image = new Rect(0, 0, 220, 150);
        var source = new Rect(175, 54, 11, 35);
        var obstacle = new Rect(147, 49, 22, 43);
        var overlay = new MangaTranslationOverlay(220, 150,
            [new(source, "这段文字需要完整显示。")])
        {
            ProtectedImageBounds = [obstacle],
        };
        using SKBitmap result = Render(overlay, image, [source, obstacle], default);

        Assert.Equal(SKColors.Red, result.GetPixel(157, 70));
        Assert.True(CountInk(result, new PixelRect(175, 35, 42, 96)) > 150);
    }

    [AvaloniaFact]
    public void BalancedBubbleInsetCanFitMoreReadableMultilineText()
    {
        var image = new Rect(0, 0, 300, 220);
        var speech = new MangaTranslationOverlayRegion(new Rect(140, 60, 87, 126), "等、等一下……\n喂……")
        {
            SafeTextBounds = new Rect(109, 71, 142, 112),
        };
        var balanced = speech with { BalancedTextBounds = new Rect(118, 57, 126, 127) };
        using SKBitmap wideLayout = Render(new MangaTranslationOverlay(300, 220, [speech]), image, [], default);
        using SKBitmap balancedLayout = Render(new MangaTranslationOverlay(300, 220, [balanced]), image, [], default);

        var translatedArea = new PixelRect(114, 55, 136, 132);
        Assert.True(CountInk(balancedLayout, translatedArea) > CountInk(wideLayout, translatedArea) * 1.15);
    }

    [AvaloniaFact]
    public void CompactCaptionDoesNotStackSpeechOneCharacterPerLine()
    {
        var image = new Rect(0, 0, 168, 236);
        var overlay = new MangaTranslationOverlay(1200, 1680,
        [
            new MangaTranslationOverlayRegion(new Rect(1040, 560, 75, 122), "等、等一下……\n喂……")
            {
                SafeTextBounds = new Rect(1011, 560, 110, 122),
            },
        ]);

        using SKBitmap result = Render(overlay, image, [], default);

        Assert.True(CountInk(result, new PixelRect(107, 67, 24, 48)) > 35);
        Assert.True(CountInk(result, new PixelRect(135, 67, 23, 48)) > 35);
        Assert.Equal(SKColors.Navy, result.GetPixel(150, 152));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyFullyCoveredReviewBoxesAllowUnrestrictedBubbleSpace(bool duplicate)
    {
        MangaOcrPoint[] owner = Box(140, 60, 32, 100);
        MangaOcrPoint[] reviewed = duplicate ? Box(147, 144, 12, 12) : Box(137, 144, 16, 12);
        var region = new MangaTranslationRegion("source", "output", 140, 60, 32, 100)
        {
            SourceRegionIds = [1],
            BubbleInterior = new(110, 54, 92, 108),
        };
        var response = new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 220, 180, [region])
        {
            RawDetections = [new(1, owner, 0.95f), new(2, reviewed, 0.64f)],
            OcrObservations =
            [
                new(1, owner, 0.95f, "source", MangaOcrDirection.Vertical, MangaOcrReview.None) { OriginalDetectionIds = [1] },
                new(2, reviewed, 0.64f, "0", MangaOcrDirection.Horizontal, MangaOcrReview.Truncated) { OriginalDetectionIds = [2] },
            ],
        };
        var coveredObservations = new HashSet<int>();
        var coveredDetections = new HashSet<int>();

        Rect? space = ReaderViewModel.GetOverlaySpace(response, region, coveredObservations, coveredDetections, out _, out var masks);

        if (duplicate)
        {
            Assert.Equal(new Rect(110, 54, 92, 108), space);
            Assert.Equal(new Rect(140, 60, 32, 100), Assert.Single(masks!).Bounds);
        }
        else Assert.Null(space);
        Assert.Equal(duplicate, coveredObservations.Contains(2));
        Assert.Equal(duplicate, coveredDetections.Contains(2));
    }

    [AvaloniaFact]
    public void MissingBubbleKeepsArtworkBetweenTwoTranslatedColumns()
    {
        var source = new Rect(80, 60, 90, 78);
        var region = new MangaTranslationRegion("こんにちは", "你好", 80, 60, 90, 78)
        {
            SourceRegionIds = [1, 2],
        };
        var page = new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 280, 210, [region])
        {
            OcrObservations =
            [
                new(1, Box(150, 60, 20, 78), 0.96f, "こんに", MangaOcrDirection.Vertical, MangaOcrReview.None),
                new(2, Box(80, 60, 20, 78), 0.95f, "ちは", MangaOcrDirection.Vertical, MangaOcrReview.None),
            ],
        };
        Rect? space = ReaderViewModel.GetOverlaySpace(page, region, [], [], out _, out var masks);
        Assert.Null(space);
        var overlay = new MangaTranslationOverlay(page.Width, page.Height,
            [new(source, region.TranslatedText) { SourceMasks = masks }]);
        using SKBitmap result = Render(overlay, new Rect(0, 0, page.Width, page.Height),
            [new Rect(150, 60, 20, 78), new Rect(80, 60, 20, 78)], source);

        Assert.Equal(SKColors.White, result.GetPixel(83, 63));
        Assert.Equal(SKColors.White, result.GetPixel(165, 63));
        Assert.Equal(SKColors.Pink, result.GetPixel(123, 63));
        Assert.True(CountInk(result, new PixelRect(80, 60, 90, 78)) > 100);
    }

    [AvaloniaFact]
    public void NestedOcrKeepsBothSourcesButChargesTheBackingOnlyOnce()
    {
        var source = new Rect(80, 60, 110, 50);
        var region = new MangaTranslationRegion("こんにちは", "你好", 80, 60, 110, 50)
        {
            SourceRegionIds = [1, 2],
        };
        var page = new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 360, 240, [region])
        {
            OcrObservations =
            [
                new(1, Box(85, 65, 95, 40), 0.88f, "こんに", MangaOcrDirection.Horizontal, MangaOcrReview.None)
                    { OriginalDetectionIds = [1] },
                new(2, Box(80, 60, 110, 50), 0.95f, "こんにちは", MangaOcrDirection.Horizontal, MangaOcrReview.None)
                    { OriginalDetectionIds = [2] },
            ],
        };
        var observations = new HashSet<int>();
        var detections = new HashSet<int>();
        ReaderViewModel.GetOverlaySpace(page, region, observations, detections, out _, out var masks);
        Assert.True(observations.SetEquals([1, 2]));
        Assert.True(detections.SetEquals([1, 2]));
        var overlay = new MangaTranslationOverlay(360, 240, [new(source, "你好") { SourceMasks = masks }]);
        using SKBitmap result = Render(overlay, new Rect(0, 0, 360, 240), [source], default);
        Assert.Equal(SKColors.White, result.GetPixel(82, 62));
        Assert.Equal(SKColors.White, result.GetPixel(187, 107));
        Assert.True(CountInk(result, new PixelRect(80, 60, 110, 50)) > 100);
    }

    [AvaloniaFact]
    public void ABoxInsideTheBoundingRectangleButOutsideTheDiamondStillCoversItsOwnText()
    {
        var source = new Rect(60, 50, 80, 80);
        var outer = new MangaTranslationMask(source, [new(100, 50), new(140, 90), new(100, 130), new(60, 90)]);
        var corner = new MangaTranslationMask(new Rect(62, 52, 8, 8), Box(62, 52, 8, 8));
        var overlay = new MangaTranslationOverlay(330, 220,
            [new(source, "译文") { SourceMasks = [outer, corner, outer] }]);
        using SKBitmap result = Render(overlay, new Rect(0, 0, 330, 220), [source], default);
        Assert.Equal(SKColors.White, result.GetPixel(65, 55));
        Assert.Equal(SKColors.White, result.GetPixel(100, 55));
        Assert.Equal(SKColors.Red, result.GetPixel(137, 127));
    }

    [AvaloniaFact]
    public void InclinedOcrPreservesCornersAndDoesNotAbsorbAReviewBoxOutsideThePolygon()
    {
        var source = new Rect(60, 50, 80, 80);
        MangaOcrPoint[] diamond = [new(100, 50), new(140, 90), new(100, 130), new(60, 90)];
        var mask = new MangaTranslationMask(source, diamond);
        Assert.False(mask.Contains(new Rect(62, 52, 8, 8)));
        Assert.True(mask.Contains(new Rect(94, 84, 12, 12)));
        var overlay = new MangaTranslationOverlay(330, 220, [new(source, "译文") { SourceMasks = [mask] }]);
        using SKBitmap result = Render(overlay, new Rect(0, 0, 330, 220), [source], default);

        Assert.Equal(SKColors.Red, result.GetPixel(63, 53));
        Assert.Equal(SKColors.Red, result.GetPixel(137, 127));
        Assert.Equal(SKColors.White, result.GetPixel(100, 55));
        Assert.True(CountInk(result, new PixelRect(61, 51, 78, 78)) > 100);
    }

    [AvaloniaFact]
    public void TextAcrossADarkGapHasAThinWhiteOutline()
    {
        var left = new Rect(62, 70, 12, 76);
        var right = new Rect(146, 70, 12, 76);
        var region = new MangaTranslationOverlayRegion(new Rect(62, 70, 96, 76), "你好")
        {
            SourceMasks = [new(left, Box(62, 70, 12, 76)), new(right, Box(146, 70, 12, 76))],
        };
        var overlay = new MangaTranslationOverlay(230, 220, [region]);
        using SKBitmap result = Render(overlay, new Rect(0, 0, 230, 220), [left, right], default);
        int white = 0;
        for (int y = 76; y < 140; y++)
        {
            for (int x = 76; x < 144; x++)
                if (result.GetPixel(x, y) == SKColors.White) white++;
        }
        Assert.True(CountInk(result, new PixelRect(76, 76, 68, 64)) > 100);
        Assert.InRange(white, 40, 3000);
        Assert.Equal(SKColors.Navy, result.GetPixel(110, 73));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptionAvoidsArtworkImmediatelyOutsideMeasuredPaper(bool blockedBelow)
    {
        using var original = new SKBitmap(220, 150, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(original))
        using (var ink = new SKPaint { Color = SKColors.DarkOrange })
        {
            canvas.Clear(new SKColor(225, 225, 225));
            canvas.DrawRect(0, 59, 220, 1, ink);
            if (blockedBelow) canvas.DrawRect(0, 68, 220, 1, ink);
            ink.Color = SKColors.Black;
            for (int x = 65; x < 134; x += 6) canvas.DrawRect(x, 62, 2, 4, ink);
        }
        var result = Assert.Single(MangaOcr.ArrangeDialogue([new(64, 60, 70, 8, "ここです")],
            original.GetPixelSpan(), original.Width, original.Height, original.RowBytes, TestContext.Current.CancellationToken));
        var paper = Assert.IsType<MangaOcrPaper>(result.Paper);
        var b = paper.Bounds;
        Assert.Equal(blockedBelow ? 2 : 1, paper.Obstacles!.Length);
        var source = new Rect(64, 60, 70, 8);
        var region = new MangaTranslationOverlayRegion(source, "在这里")
        {
            SourceMasks = [new(source, Box(64, 60, 70, 8))],
            SafeTextBounds = new Rect(b.X, b.Y, b.Width, b.Height),
            PaperGray = paper.Gray,
            PaperObstacles = paper.Obstacles,
        };
        var overlay = new MangaTranslationOverlay(220, 150, [region]);
        var image = new Rect(0, 0, 220, 150);
        using var encoded = original.Encode(SKEncodedImageFormat.Png, 100);
        using var sourceImage = new Bitmap(encoded.AsStream());
        using var bitmap = new RenderTargetBitmap(new PixelSize(220, 150), new Vector(96, 96));
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            context.DrawImage(sourceImage, image);
            overlay.Draw(context, image, image);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        using SKBitmap actual = SKBitmap.Decode(stream);
        for (int x = 0; x < 220; x++)
        {
            Assert.Equal(SKColors.DarkOrange, actual.GetPixel(x, 59));
            if (blockedBelow) Assert.Equal(SKColors.DarkOrange, actual.GetPixel(x, 68));
        }
        if (blockedBelow)
            Assert.True(original.GetPixelSpan().SequenceEqual(actual.GetPixelSpan()));
        else
            Assert.True(CountCaptionInk(actual, new PixelRect(70, 68, 60, 20)) > 20);
    }

    [AvaloniaFact]
    public void FaintPaperChangesAndScatteredDarkPixelsCannotFenceInALabel()
    {
        using var original = new SKBitmap(220, 150, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(original))
        using (var ink = new SKPaint { Color = SKColors.LightGray })
        {
            canvas.Clear(new SKColor(230, 230, 230));
            canvas.DrawRect(0, 59, 220, 1, ink);
            canvas.DrawRect(0, 68, 220, 1, ink);
            ink.Color = SKColors.Black;
            foreach (int x in new[] { 64, 79, 121, 133 })
                canvas.DrawRect(x, 68, 1, 1, ink);
        }
        var result = Assert.Single(MangaOcr.ArrangeDialogue([new(64, 60, 70, 8, "ここです")],
            original.GetPixelSpan(), original.Width, original.Height, original.RowBytes, TestContext.Current.CancellationToken));
        var paper = Assert.IsType<MangaOcrPaper>(result.Paper);
        Assert.Equal(8, paper.Bounds.Height);
        Assert.Null(paper.Obstacles);
        var source = new Rect(64, 60, 70, 8);
        var b = paper.Bounds;
        var region = new MangaTranslationOverlayRegion(source, "在这里")
        {
            SourceMasks = [new(source, Box(64, 60, 70, 8))],
            SafeTextBounds = new Rect(b.X, b.Y, b.Width, b.Height),
            PaperGray = paper.Gray,
            PaperObstacles = paper.Obstacles,
        };
        using SKBitmap rendered = Render(new MangaTranslationOverlay(220, 150, [region]),
            new Rect(0, 0, 220, 150), [source], default);
        Assert.Equal(new SKColor(230, 230, 230), rendered.GetPixel(65, 63));
        Assert.True(CountCaptionInk(rendered, new PixelRect(72, 50, 55, 28)) > 35);
    }

    [AvaloniaFact]
    public void SmallLabelCanCoverTheEndsOfTheOriginalOnlyWhenThePaperIsClearAndTheSourceIsSafe()
    {
        var source = new Rect(64, 60, 70, 8);
        var region = new MangaTranslationOverlayRegion(source, "在这里")
        {
            SourceMasks = [new(source, Box(64, 60, 70, 8))],
            PaperGray = 225,
        };
        var image = new Rect(0, 0, 220, 150);
        var clear = new MangaTranslationOverlay(220, 150, [region]);
        var blocked = new MangaTranslationOverlay(220, 150, [region])
        {
            ProtectedImageBounds = [new Rect(128, 55, 15, 20)],
        };
        using SKBitmap first = Render(clear, image, [source], default);
        using SKBitmap repeat = Render(clear, image, [source], default);
        using SKBitmap neighbor = Render(blocked, image, [source], default);
        Assert.Equal(new SKColor(225, 225, 225), first.GetPixel(66, 65));
        Assert.Equal(first.GetPixel(66, 65), first.GetPixel(131, 65));
        Assert.True(first.GetPixelSpan().SequenceEqual(repeat.GetPixelSpan()));
        Assert.Equal(SKColors.Red, neighbor.GetPixel(131, 65));
        Assert.True(CountCaptionInk(neighbor, new PixelRect(72, 50, 55, 28)) > 35);
    }

    [AvaloniaFact]
    public void InPlaceFallbackCannotErasePartiallyOverlappingUntranslatedText()
    {
        var source = new Rect(58, 64, 78, 68);
        var protectedText = new Rect(118, 52, 20, 32);
        var overlay = new MangaTranslationOverlay(260, 210, [new(source, "你好")])
        {
            ProtectedImageBounds = [protectedText],
        };
        using SKBitmap result = Render(overlay, new Rect(0, 0, 260, 210), [source, protectedText], default);

        Assert.Equal(SKColors.Red, result.GetPixel(129, 72));
        Assert.Equal(SKColors.Red, result.GetPixel(60, 130));
        Assert.True(CountCaptionInk(result, new PixelRect(60, 65, 74, 65)) > 35);
    }

    [AvaloniaFact]
    public void SingleWordInLargeBubbleKeepsOriginalMaskAndLimitsTheInkSize()
    {
        var source = new Rect(129, 71, 32, 76);
        var paper = new Rect(55, 31, 180, 156);
        var overlay = new MangaTranslationOverlay(300, 220, [new(source, "喂") { SafeTextBounds = paper }]);
        using SKBitmap result = Render(overlay, new Rect(0, 0, 300, 220), [source], paper);

        Assert.Equal(SKColors.White, result.GetPixel(131, 74));
        Assert.Equal(SKColors.Pink, result.GetPixel(115, 108));
        Assert.True(CountInk(result, new PixelRect(120, 84, 50, 50)) > 200);
        Assert.Equal(0, CountInk(result, new PixelRect(56, 32, 178, 49)));
        Assert.Equal(0, CountInk(result, new PixelRect(56, 138, 178, 48)));
    }

    [AvaloniaFact]
    public void ZoomedBubbleEdgeKeepsOriginalAndFallsBackToACaptionWhenCappedInkIsOffscreen()
    {
        var source = new Rect(129, 71, 32, 76);
        var paper = new Rect(55, 31, 180, 156);
        var overlay = new MangaTranslationOverlay(300, 220, [new(source, "喂") { SafeTextBounds = paper }]);
        // 4 倍放大后，原字左侧 24 DIP 仍可见，白底面积低于 7200，但字形中心已在右边界外 40 DIP。
        var viewport = new Rect(0, 0, 540, 280);
        using SKBitmap result = Render(overlay, new Rect(0, -296, 1200, 880),
            [new Rect(516, -12, 128, 304)], new Rect(220, -172, 720, 624), viewport);

        Assert.Equal(SKColors.Red, result.GetPixel(526, 33));
        Assert.Equal(SKColors.Red, result.GetPixel(526, 245));
        Assert.True(CountCaptionInk(result, new PixelRect(221, 1, 318, 278)) > 35);
    }

    private static MangaOcrPoint[] Box(int x, int y, int width, int height) =>
        [new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)];

    private static SKBitmap Render(MangaTranslationOverlay overlay, Rect image, Rect[] original, Rect paper,
        Rect? viewport = null)
    {
        Rect view = viewport ?? image;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)view.Width, (int)view.Height), new Vector(96, 96));
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.Navy, image);
            context.FillRectangle(Brushes.Pink, paper);
            foreach (Rect region in original) context.FillRectangle(Brushes.Red, region);
            overlay.Draw(context, image, view);
        }
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        return SKBitmap.Decode(encoded);
    }

    [Theory]
    [InlineData("zh-CN", FlowDirection.LeftToRight)]
    [InlineData("zh-Hant", FlowDirection.LeftToRight)]
    [InlineData("en", FlowDirection.LeftToRight)]
    [InlineData("ar", FlowDirection.RightToLeft)]
    [InlineData("he", FlowDirection.RightToLeft)]
    public void ParagraphDirectionFollowsTargetLanguage(string targetLanguage, FlowDirection direction)
    {
        var overlay = new MangaTranslationOverlay(400, 300, [], targetLanguage);
        Assert.Equal(direction, overlay.TextFlowDirection);
    }

    // 无边框的 12 DIP 小标签按抗锯齿笔画计数，排除合成页的彩色原文和背景。
    private static int CountCaptionInk(SKBitmap image, PixelRect bounds)
    {
        int count = 0;
        for (int y = bounds.Y; y < bounds.Bottom; y++)
        {
            for (int x = bounds.X; x < bounds.Right; x++)
            {
                SKColor pixel = image.GetPixel(x, y);
                if (pixel.Red < 215 && pixel.Green < 215 && pixel.Blue < 215 &&
                    Math.Abs(pixel.Red - pixel.Blue) < 96) count++;
            }
        }
        return count;
    }

    private static int CountInk(SKBitmap image, PixelRect bounds)
    {
        int count = 0;
        for (int y = bounds.Y; y < bounds.Bottom; y++)
        {
            for (int x = bounds.X; x < bounds.Right; x++)
            {
                SKColor pixel = image.GetPixel(x, y);
                if (pixel.Red < 80 && pixel.Green < 80 && pixel.Blue < 80) count++;
            }
        }

        return count;
    }
}
