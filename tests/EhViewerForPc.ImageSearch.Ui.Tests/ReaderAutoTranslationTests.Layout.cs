using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using EhViewerForPc.Controls;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Services;
using SkiaSharp;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class ReaderAutoTranslationTests
{
    [AvaloniaTheory]
    [InlineData(920, 760, false)]
    [InlineData(740, 760, false)]
    [InlineData(640, 760, false)]
    [InlineData(540, 420, false)]
    [InlineData(920, 760, true)]
    [InlineData(740, 760, true)]
    [InlineData(640, 760, true)]
    [InlineData(540, 420, true)]
    public async Task TwoColumnsKeepTheGapWhenTheReaderDisplaysATranslation(int width, int height, bool light)
    {
        using var fixture = new Fixture();
        fixture.Services.Settings.DefaultReadingMode = ReadingMode.Single;
        fixture.Services.SaveReaderAutoTranslation(true);
        using var page = fixture.CreateReader();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var window = new Window
        {
            Width = width, Height = height, Content = page,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark,
        };
        try
        {
            window.Show();
            var request = await fixture.Requests.Reader.ReadAsync(deadline.Token);
            var view = page.FindControl<ZoomPanView>("SingleView")!;
            var region = new MangaTranslationRegion("こんにちは", "你好", 58, 99, 44, 42)
            {
                SourceRegionIds = [1, 2],
            };
            request.Completion.SetResult(new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion,
                160, 240, [region])
            {
                OcrObservations = [Column(1, 94, "こんに"), Column(2, 58, "ちは")],
            });
            await WaitForAsync(() => view.TranslationOverlay is not null, deadline.Token);
            window.UpdateLayout();
            using SKBitmap translated = Capture(window);
            // 合成页居中，两列原字分处中线两边，在原字顶部取样避开译文字形。
            Point center = view.TranslatePoint(new Point(view.Bounds.Width / 2, view.Bounds.Height / 2), window)!.Value;
            double scale = view.Bounds.Height / 240;
            int x = (int)center.X;
            int y = (int)(center.Y - 18 * scale);
            int right = (int)(center.X + 18 * scale);
            Assert.Equal(SKColors.White, translated.GetPixel(right, y));
            Assert.Equal(SKColors.White, translated.GetPixel((int)(center.X - 18 * scale), y));
            Assert.Equal(SKColors.Orange, translated.GetPixel(x, y));
            int ink = 0;
            for (int row = (int)(center.Y - 15 * scale); row < center.Y + 15 * scale; row++)
            {
                for (int column = (int)(center.X - 20 * scale); column < center.X + 20 * scale; column++)
                    if (translated.GetPixel(column, row).Red < 80) ink++;
            }
            Assert.True(ink > 80, $"窗口 {width}×{height} 的译文墨迹仅 {ink} 像素。");

            page.ViewModel.ToggleTranslationImageCommand.Execute(null);
            await WaitForAsync(() => view.TranslationOverlay is null, deadline.Token);
            using SKBitmap original = Capture(window);
            Assert.Equal(SKColors.Orange, original.GetPixel(right, y));
        }
        finally { window.Close(); }

        static MangaOcrObservation Column(int id, int x, string text) =>
            new(id, [new(x, 99), new(x + 8, 99), new(x + 8, 141), new(x, 141)],
                0.95f, text, MangaOcrDirection.Vertical, MangaOcrReview.None);

        static SKBitmap Capture(Window window)
        {
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            using var stream = new MemoryStream();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            return SKBitmap.Decode(stream);
        }
    }
}
