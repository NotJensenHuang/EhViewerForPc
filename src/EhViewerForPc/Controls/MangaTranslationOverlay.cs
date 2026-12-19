using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using EhViewerForPc.Services;

namespace EhViewerForPc.Controls;

internal static class ReaderTranslationImageReady
{
    public static readonly RoutedEvent<RoutedEventArgs> Event =
        RoutedEvent.Register<Control, RoutedEventArgs>("ReaderTranslationImageReady", RoutingStrategies.Bubble);

    public static void Raise(Control source) => source.RaiseEvent(new RoutedEventArgs(Event));
}

public readonly record struct MangaTranslationOverlayRegion(Rect Bounds, string Translation)
{
    internal Rect? SafeTextBounds { get; init; }
    internal Rect? BalancedTextBounds { get; init; }
    internal MangaTranslationMask[]? SourceMasks { get; init; }
    internal byte? PaperGray { get; init; }
    internal int? PaperRgb { get; init; }
    internal MangaOcrLayoutBounds[]? PaperObstacles { get; init; }
}

/// <summary>在用于识别的定向图片坐标中排版，绘制时复用阅读器的图像矩形。</summary>
public sealed partial class MangaTranslationOverlay
{
    internal const double MinimumDisplayFontSize = 12;
    private const double FittedPaperFontSize = 11;
    private const double CoordinateTolerance = 1e-8;
    private const double MaximumDisplayFontSize = 48;
    private const double MaximumBackingArea = 28_000;
    private const double MaximumBackingFraction = 0.18;
    private const int ShortTranslationLength = 6;
    private const double MaximumShortBackingArea = 7_200;
    private const double MaximumShortBackingFraction = 0.10;
    private const double MaximumCaptionArea = 10_000;
    private const double MaximumCaptionFraction = 0.30;
    private const double MaximumCaptionWidth = 256;
    private const double MaximumCaptionHeight = 96;
    private const int MaximumTextElements = 384;
    private const double CaptionPadding = 2;
    private const double MinimumCjkCaptionWidth = 4 * MinimumDisplayFontSize + 2 * CaptionPadding;
    private readonly IBrush[] _backings;
    private readonly CaptionCache[] _captions;
    private readonly (CaptionLayout? Caption, Rect Bounds, bool MaskSource)[] _placedCaptions;
    private Rect _lastImage;
    private Rect _lastVisible;
    private readonly List<Rect> _occupied;
    private readonly MangaTranslationOverlayRegion[] _regions;
    private readonly RegionLayout?[] _layouts;
    private readonly (double Scale, bool FitPage, RegionLayout? Layout)[] _tightLayouts;
    private readonly RegionLayout?[] _activeLayouts;
    private readonly bool[] _layoutMeasured;
    private readonly bool[] _drawInPlace;
    private readonly bool[] _shortTranslations;
    private readonly Rect[] _textBounds;
    private readonly Rect[] _visibleSources;
    private readonly CultureInfo _culture;
    private readonly FlowDirection _flowDirection;
    private readonly Typeface _typeface;

    public MangaTranslationOverlay(
        int width, int height, IReadOnlyList<MangaTranslationOverlayRegion> regions, string targetLanguage = "zh-CN")
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        _regions = regions.ToArray();
        for (int i = 0; i < _regions.Length; i++)
            if (_regions[i].SourceMasks is { Length: > 1 } masks)
                _regions[i] = _regions[i] with { SourceMasks = MangaTranslationMask.RemoveContained(masks) };
        _layouts = new RegionLayout?[_regions.Length];
        _tightLayouts = new (double, bool, RegionLayout?)[_regions.Length];
        _activeLayouts = new RegionLayout?[_regions.Length];
        _backings = Array.ConvertAll(_regions, static region =>
        {
            if (region.PaperRgb is int rgb)
                return (IBrush)new ImmutableSolidColorBrush(Color.FromUInt32(0xff000000 | (uint)rgb));
            return region.PaperGray is byte gray && gray is >= 195 and < 255
                ? new ImmutableSolidColorBrush(Color.FromRgb(gray, gray, gray)) : Brushes.White;
        });
        _layoutMeasured = new bool[_regions.Length];
        _drawInPlace = new bool[_regions.Length];
        _shortTranslations = Array.ConvertAll(_regions,
            static region => FitsTextBudget(region.Translation.AsSpan().Trim(), ShortTranslationLength));
        _visibleSources = new Rect[_regions.Length];
        _captions = new CaptionCache[_regions.Length];
        _placedCaptions = new (CaptionLayout?, Rect, bool)[_regions.Length];
        _occupied = new List<Rect>(_regions.Length);
        _culture = CultureInfo.GetCultureInfo(targetLanguage);
        _flowDirection = _culture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _typeface = new Typeface(_culture.TwoLetterISOLanguageName switch
        {
            "zh" when _culture.Name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
                _culture.Name is "zh-TW" or "zh-HK" or "zh-MO" => "Microsoft JhengHei UI, Microsoft JhengHei, Segoe UI",
            "zh" => "Microsoft YaHei UI, Microsoft YaHei, Segoe UI",
            "ja" => "Yu Gothic UI, Yu Gothic, Segoe UI",
            "ko" => "Malgun Gothic, Segoe UI",
            _ => "Segoe UI",
        });
        _textBounds = ChooseTextBounds(new Rect(0, 0, width, height));
    }

    public int Width { get; }
    public int Height { get; }
    internal FlowDirection TextFlowDirection => _flowDirection;
    internal ReaderTranslationImage? ImageSource { get; init; }
    internal Rect[] ProtectedImageBounds { get; init; } = [];

    internal bool Matches(ReaderTranslationImage? image) => ImageSource is { } source && source == image;

    internal void Draw(DrawingContext context, Rect image, Rect viewport)
    {
        Rect visible = image.Intersect(viewport);
        if (visible.Width <= 0 || visible.Height <= 0) return;

        double scaleX = image.Width / Width;
        double scaleY = image.Height / Height;
        double largestScale = Math.Max(scaleX, scaleY);
        var visiblePixels = new Rect((visible.X - image.X) / scaleX, (visible.Y - image.Y) / scaleY,
            visible.Width / scaleX, visible.Height / scaleY);
        // 同一页静止重绘时直接复用位置；只有位移、缩放或可见裁剪变化才重新避让。
        if (_lastImage != image || _lastVisible != visible)
        {
            Arrange(image, visible, visiblePixels, scaleX, scaleY, largestScale);
            _lastImage = image;
            _lastVisible = visible;
        }

        using var clipToView = context.PushClip(visible);
        using (context.PushTransform(Matrix.CreateScale(scaleX, scaleY) * Matrix.CreateTranslation(image.X, image.Y)))
        {
            for (int i = 0; i < _regions.Length; i++)
            {
                if (!_drawInPlace[i] && !_placedCaptions[i].MaskSource) continue;
                MangaTranslationOverlayRegion region = _regions[i];
                Rect cover = region.Bounds.Intersect(visiblePixels);
                if (cover.Width <= 0 || cover.Height <= 0) continue;

                if (region.SourceMasks is { Length: > 0 } sourceMasks)
                {
                    foreach (MangaTranslationMask mask in sourceMasks) mask.Draw(context, cover, _backings[i]);
                }
                else
                {
                    context.FillRectangle(_backings[i], cover);
                }
            }

            for (int i = 0; i < _layouts.Length; i++)
            {
                RegionLayout? layout = _activeLayouts[i];
                if (!_drawInPlace[i] || layout is null ||
                    !layout.Bounds.Intersects(visiblePixels)) continue;
                layout.Draw(context, largestScale, Math.Min(scaleX, scaleY));
            }
        }

        for (int i = 0; i < _placedCaptions.Length; i++)
        {
            var (caption, box, _) = _placedCaptions[i];
            if (caption is null) continue;
            context.DrawRectangle(_backings[i], null, box, 2, 2);
            context.DrawText(caption.Text, new Point(box.X + CaptionPadding, box.Y + CaptionPadding));
        }
    }

    private void Arrange(Rect image, Rect visible, Rect visiblePixels, double scaleX, double scaleY, double largestScale)
    {
        double displayScale = Math.Min(scaleX, scaleY);
        // 适配整页的居中运算可能使图像某条边落在视口外几个浮点末位。
        bool fitPage = largestScale < 1 &&
            visible.Left - image.Left <= CoordinateTolerance && visible.Top - image.Top <= CoordinateTolerance &&
            image.Right - visible.Right <= CoordinateTolerance && image.Bottom - visible.Bottom <= CoordinateTolerance;
        double visibleArea = visible.Width * visible.Height;
        double backingLimit = Math.Min(MaximumBackingArea, visibleArea * MaximumBackingFraction);
        double shortBackingLimit = Math.Min(MaximumShortBackingArea, visibleArea * MaximumShortBackingFraction);
        double captionLimit = Math.Min(MaximumCaptionArea, visibleArea * MaximumCaptionFraction);
        var imagePixels = new Rect(0, 0, Width, Height);
        Rect ToScreen(Rect rect) => new(image.X + rect.X * scaleX, image.Y + rect.Y * scaleY,
            rect.Width * scaleX, rect.Height * scaleY);

        _occupied.Clear();
        Array.Clear(_drawInPlace);
        Array.Clear(_placedCaptions);
        Array.Clear(_activeLayouts);
        foreach (Rect protectedBounds in ProtectedImageBounds)
        {
            Rect visibleBounds = ToScreen(protectedBounds).Intersect(visible);
            if (visibleBounds.Width > 0 && visibleBounds.Height > 0) _occupied.Add(visibleBounds);
        }
        for (int i = 0; i < _visibleSources.Length; i++)
            _visibleSources[i] = ToScreen(_regions[i].Bounds).Intersect(visible);

        bool pending = false;
        for (int i = 0; i < _regions.Length; i++)
        {
            Rect source = _regions[i].Bounds.Intersect(imagePixels);
            Rect text = _textBounds[i];
            if (!source.Intersects(visiblePixels) && !text.Intersects(visiblePixels)) continue;
            // 避让失败时即使原框能容纳译文，也不能把原字和待核对的邻字一起刷白。
            if (MeasureBacking(_regions[i], source.Intersect(visiblePixels)) * scaleX * scaleY >
                    (_shortTranslations[i] ? shortBackingLimit : backingLimit) ||
                HasCollision(_visibleSources[i], i)) continue;
            RegionLayout? layout = MeasureLayout(i, source);
            if (layout is null) continue;
            if (layout.FontSize * displayScale < MinimumDisplayFontSize)
            {
                layout = MeasureTightLayout(i, layout.Bounds, displayScale, fitPage);
                if (layout is null) continue;
            }
            Rect placed = ToScreen(layout.Bounds).Intersect(visible);
            if (placed.Width <= 0 || placed.Height <= 0 ||
                (layout.Bounds != source && HasCollision(placed, i)) ||
                !layout.HasVisibleInk(visiblePixels, largestScale, displayScale)) continue;
            _activeLayouts[i] = layout;
            if (layout.Bounds != source && layout.Bounds != text)
            {
                // 借用公共余白的备选要等邻区先排完，以免抢占后一个气泡已分到的纸底。
                pending = true;
                continue;
            }
            _drawInPlace[i] = true;
            _occupied.Add(placed);
        }

        if (pending)
        {
            for (int i = 0; i < _activeLayouts.Length; i++)
            {
                if (_drawInPlace[i] || _activeLayouts[i] is not { } alternative) continue;
                Rect placed = ToScreen(alternative.Bounds).Intersect(visible);
                if (HasCollision(placed, i))
                {
                    _activeLayouts[i] = null;
                    continue;
                }
                _drawInPlace[i] = true;
                _occupied.Add(placed);
            }
        }

        Rect available = visible.Deflate(new Thickness(2));
        if (available.Width <= 2 * CaptionPadding || available.Height <= 2 * CaptionPadding) return;
        var captionSpace = new Size(Math.Min(available.Width, MaximumCaptionWidth), Math.Min(available.Height, MaximumCaptionHeight));
        Span<Rect> obstacles = stackalloc Rect[4];
        for (int i = 0; i < _regions.Length; i++)
        {
            // 气泡外标签以屏幕 DIP 绘制，缩放和平移只改变锚点和可用空间。
            if (_drawInPlace[i]) continue;
            Rect anchor = ToScreen(_textBounds[i]).Intersect(visible);
            if (anchor.Width <= 0 || anchor.Height <= 0) anchor = _visibleSources[i];
            if (anchor.Width <= 0 || anchor.Height <= 0) continue;
            int count = 0;
            if (_regions[i].PaperObstacles is { } lines)
            {
                foreach (var line in lines)
                    obstacles[count++] = ToScreen(new Rect(line.X, line.Y, line.Width, line.Height));
            }
            CaptionLayout? caption = null;
            Rect box = default;
            Rect original = _visibleSources[i];
            double originalArea = original.Width * original.Height;
            double bestCovered = 0;
            double spill = double.PositiveInfinity;
            foreach (CaptionLayout candidate in MeasureCaptions(i, captionSpace, anchor.Width))
            {
                if (candidate.Compact && caption is { Compact: false } && bestCovered >= originalArea * 0.5) break;
                if (candidate.Size.Width * candidate.Size.Height > captionLimit) continue;
                if (FindCaptionPosition(anchor, candidate.Size, available, i, obstacles[..count]) is not { } placement) continue;
                Rect overlap = placement.Intersect(anchor);
                Rect onOriginal = placement.Intersect(original);
                double obscured = onOriginal.Width * onOriginal.Height;
                // 同时计入露出的原字面积，避免贴着页边横跨整行却只覆盖一小截竖排。
                double outside = placement.Width * placement.Height - overlap.Width * overlap.Height +
                    originalArea - obscured;
                if (outside >= spill) continue;
                spill = outside;
                bestCovered = obscured;
                box = placement;
                caption = candidate;
                if (spill <= 0) break;
            }
            if (caption is null) continue;

            // 标签确实压住了原字且底色已知时，补齐它两侧仍露出的原文。标签仍计作外扩，
            // 不允许通过此路径越过白底预算、抹去被裁切的字或碰到未翻译的邻字。
            MangaTranslationOverlayRegion region = _regions[i];
            Rect source = ToScreen(region.Bounds);
            Rect covered = box.Intersect(source);
            double sourceArea = source.Width * source.Height;
            double overlapArea = covered.Width * covered.Height;
            bool maskSource = region.SourceMasks is { Length: > 0 } &&
                (region.PaperGray is not null || region.SafeTextBounds is not null) &&
                visible.Contains(source) && overlapArea >= sourceArea * 0.5 &&
                sourceArea <= (_shortTranslations[i] ? shortBackingLimit : backingLimit) &&
                sourceArea + box.Width * box.Height - overlapArea <= captionLimit &&
                !HasCollision(source, i);
            _occupied.Add(box);
            _placedCaptions[i] = (caption, box, maskSource);
        }
    }

    // 白底按实际可见画面保守估计。超限时保留原画，只尝试用可读的小标签展示译文。
    private static double MeasureBacking(MangaTranslationOverlayRegion region, Rect cover)
    {
        if (region.SourceMasks is not { Length: > 0 } masks) return cover.Width * cover.Height;
        double area = 0;
        foreach (MangaTranslationMask mask in masks)
        {
            Rect clipped = mask.Bounds.Intersect(cover);
            area += clipped.Width * clipped.Height;
        }
        return area;
    }

    private RegionLayout? MeasureLayout(int index, Rect source)
    {
        if (_layoutMeasured[index]) return _layouts[index];
        Rect textBounds = _textBounds[index];
        string translation = _regions[index].Translation;
        RegionLayout? best = _layouts[index] is { } measured && measured.Bounds == textBounds
            ? measured : CreateLayout(textBounds, translation);
        if (textBounds != source && (best is null || !TextArea(textBounds).Contains(TextArea(source))))
        {
            RegionLayout? sourceLayout = CreateLayout(source, translation);
            if (sourceLayout is not null && (best is null || sourceLayout.FontSize > best.FontSize)) best = sourceLayout;
        }
        // 没有可靠的浅底气泡时，列间空隙或斜框外可能是深色画面。只给这类译文加细描边。
        if (best is not null) PrepareLayout(best, _regions[index], source);
        _layouts[index] = best;
        _layoutMeasured[index] = true;
        return best;
    }

    private static void PrepareLayout(RegionLayout layout, MangaTranslationOverlayRegion region, Rect source)
    {
        // 开放纸底的余量只为排下小字，不把短标题放大成整块海报。
        if (region.PaperGray is not null)
            layout.ReferenceSize = Math.Min(source.Width, source.Height);
        else if (layout.Bounds == source && region.SourceMasks is { Length: > 0 } masks &&
            (masks.Length > 1 || !masks[0].Contains(TextArea(source))))
            layout.PrepareOutline();
    }

    private RegionLayout? MeasureTightLayout(int index, Rect bounds, double scale, bool fitPage)
    {
        ref var cached = ref _tightLayouts[index];
        if (cached.Scale == scale && cached.FitPage == fitPage) return cached.Layout;
        MangaTranslationOverlayRegion region = _regions[index];
        string text = region.Translation.Trim();
        Rect paper = _textBounds[index];
        RegionLayout? layout = FitInk(paper, text, MinimumDisplayFontSize / scale);
        if (layout is null && bounds != paper)
            layout = FitInk(bounds, text, MinimumDisplayFontSize / scale);
        // 只在整页缩小、黑字和经像素确认的浅底上允许中文紧排到 11 DIP。
        // 放大、局部裁剪、混排和标签仍走常规字号。未证实底色的原框不能放宽。
        bool allowSmall = layout is null && fitPage && region.SourceMasks is { Length: > 0 } &&
            _culture.TwoLetterISOLanguageName == "zh" && CanSetInColumns(text) &&
            (region.SafeTextBounds?.Contains(paper) == true || region.BalancedTextBounds?.Contains(paper) == true);
        if (allowSmall) layout = FitInk(paper, text, FittedPaperFontSize / scale);
        layout ??= TryAlternative(MinimumDisplayFontSize / scale);
        if (layout is null && allowSmall) layout = TryAlternative(FittedPaperFontSize / scale);
        if (layout is not null) PrepareLayout(layout, region, region.Bounds);
        cached = (scale, fitPage, layout);
        return layout;

        RegionLayout? TryAlternative(double size)
        {
            // 共享空白按句长预分配，可能恰好少了半列。再检查气泡真实可用的另一个长宽比；
            // 原框、已排译文和未翻译区仍由 Arrange 逐一做最终碰撞检查。
            if (region.BalancedTextBounds is { } tall && !paper.Contains(tall) &&
                tall.Intersects(region.Bounds) && FitInk(tall, text, size) is { } alternative)
                return alternative;
            if (region.SafeTextBounds is { } wide && !paper.Contains(wide) &&
                wide.Intersects(region.Bounds)) return FitInk(wide, text, size);
            return null;
        }
    }

    private RegionLayout? FitInk(Rect bounds, string text, double size)
    {
        if (bounds.Width < size * 0.88 || bounds.Height < size * 0.8) return null;
        bool cjk = _culture.TwoLetterISOLanguageName is "zh" or "ja" or "ko";
        int columns = (int)Math.Floor(bounds.Width / size + 0.12);
        int rows = (int)Math.Floor(bounds.Height / size + 0.08);
        RegionLayout? layout = null;
        if (bounds.Height > bounds.Width * 1.25 && _culture.TwoLetterISOLanguageName == "zh" && rows > 1)
        {
            int needed = (text.Length + rows - 1) / rows;
            if (needed <= columns && ArrangeColumns(text, needed, rows) is { } vertical)
                layout = Fit(vertical, needed * size + 0.1, Math.Clamp(bounds.Height / (size * rows), 1, 1.08));
        }
        layout ??= Fit(text, bounds.Width, 1.2);
        if (layout is null && cjk && columns > 0)
            layout = Fit(text, Math.Max(bounds.Width, columns * size + 0.1), 1.05);
        return layout;

        RegionLayout? Fit(string content, double width, double spacing)
        {
            FormattedText formatted = CreateText(content, size, width);
            if (cjk) formatted.LineHeight = size * spacing;
            if (formatted.Width > width || formatted.Height > bounds.Height + size) return null;
            if (formatted.BuildGeometry(default)?.Bounds is not { Width: > 0, Height: > 0 } ink ||
                ink.Width > bounds.Width || ink.Height > bounds.Height) return null;
            var origin = new Point(bounds.Center.X - ink.Center.X, bounds.Center.Y - ink.Center.Y);
            return new RegionLayout(bounds, formatted, origin, size);
        }
    }

    private CaptionLayout[] MeasureCaptions(int index, Size space, double anchorWidth)
    {
        // 避免为了少量外扩把正常对白挤成单字一行。短句仍按实际文字宽度收紧。
        bool isCjk = _culture.TwoLetterISOLanguageName is "zh" or "ja" or "ko";
        double minimum = Math.Min(space.Width, isCjk ? MinimumCjkCaptionWidth : 24);
        double width = Math.Clamp(Math.Ceiling(anchorWidth / 4) * 4, minimum, space.Width);
        if (_captions[index] is { Layouts: { } cached } cache && cache.Space == space && cache.Width == width)
            return cached;

        string translation = _regions[index].Translation.Trim();
        var layouts = new List<CaptionLayout>(10);
        if (FitsTextBudget(translation))
        {
            double previous = 0;
            foreach (double option in (ReadOnlySpan<double>)[width * 0.75, width, width * 1.35, width * 1.85,
                         width * 2.6, width * 3.6, width * 5, space.Width])
            {
                double extent = Math.Min(space.Width, Math.Max(minimum, option));
                if (extent <= previous) continue;
                previous = extent;
                if (MeasureCaption(translation, extent, space.Height, MinimumDisplayFontSize) is { } layout)
                    layouts.Add(layout);
            }

            // 页缘或邻字挡住常规宽度时，仍可尝试容纳两个或三个全角字的窄排。
            if (isCjk)
            {
                int firstColumn = FitsTextBudget(translation, 1) ? 1 : 2;
                for (int columns = firstColumn; columns <= 3; columns++)
                {
                    double extent = columns * MinimumDisplayFontSize + 2 * CaptionPadding;
                    if (extent < minimum && MeasureCaption(translation, extent, space.Height, MinimumDisplayFontSize) is { } layout)
                        layouts.Add(layout with { Compact = true });
                }
            }
        }
        var result = layouts.ToArray();
        _captions[index] = new CaptionCache(space, width, result);
        return result;
    }

    private CaptionLayout? MeasureCaption(string text, double width, double height, double fontSize)
    {
        double contentWidth = width - 2 * CaptionPadding;
        FormattedText formatted = CreateText(text, fontSize, contentWidth);
        if (formatted.Width > contentWidth || formatted.Height + 2 * CaptionPadding > height) return null;
        if (formatted.Width + 0.5 < contentWidth)
        {
            // 短译文不必占用整块预留宽度，也可为相邻气泡留下位置。
            FormattedText narrower = CreateText(text, fontSize, formatted.Width + 0.5);
            if (narrower.Height <= formatted.Height)
            {
                width = formatted.Width + 0.5 + 2 * CaptionPadding;
                formatted = narrower;
            }
        }
        return new CaptionLayout(new Size(width, formatted.Height + 2 * CaptionPadding), formatted);
    }

    private bool HasCollision(Rect box, int owner, ReadOnlySpan<Rect> obstacles = default)
    {
        // 同一条共享边界通过 x * scale + width * scale 和 (x + width) * scale
        // 换算后会有舍入差异。仅忽略远小于一个物理像素的浮点误差。
        if (box.Width > 2 * CoordinateTolerance && box.Height > 2 * CoordinateTolerance)
            box = box.Deflate(new Thickness(CoordinateTolerance));
        foreach (Rect obstacle in obstacles)
            if (box.Intersects(obstacle)) return true;
        foreach (Rect occupied in _occupied)
            if (box.Intersects(occupied)) return true;
        for (int i = 0; i < _visibleSources.Length; i++)
            if (i != owner && box.Intersects(_visibleSources[i])) return true;
        return false;
    }

    private Rect? FindCaptionPosition(Rect anchor, Size size, Rect available, int owner, ReadOnlySpan<Rect> obstacles)
    {
        double right = available.Right - size.Width;
        double bottom = available.Bottom - size.Height;
        Span<double> xs = stackalloc double[15];
        Span<double> ys = stackalloc double[15];
        int nx = InitAxis(xs, anchor.Left, anchor.Right, size.Width, available.Left, right);
        int ny = InitAxis(ys, anchor.Top, anchor.Bottom, size.Height, available.Top, bottom);
        Rect? best = null;
        double bestOverlap = 0;
        double bestDistance = double.PositiveInfinity;
        double minimumOverlap = Math.Min(anchor.Width * anchor.Height, size.Width * size.Height) * 0.2;
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
            {
                // 密排竖列之间的空隙常常只够刚好贴边，常用位置全被挡住时再探测邻框边缘。
                foreach (Rect obstacle in obstacles)
                    AddEdges(obstacle, anchor, size, xs, ys, ref nx, ref ny);
                foreach (Rect obstacle in _occupied)
                    AddEdges(obstacle, anchor, size, xs, ys, ref nx, ref ny);
                for (int i = 0; i < _visibleSources.Length; i++)
                    if (i != owner) AddEdges(_visibleSources[i], anchor, size, xs, ys, ref nx, ref ny);
            }
            for (int iy = 0; iy < ny; iy++)
            {
                for (int ix = 0; ix < nx; ix++)
                {
                    if (pass == 1 && ix < 7 && iy < 7) continue;
                    var box = new Rect(new Point(Math.Clamp(xs[ix], available.Left, right),
                        Math.Clamp(ys[iy], available.Top, bottom)), size);
                    Rect intersection = box.Intersect(anchor);
                    double overlap = intersection.Width * intersection.Height;
                    Vector offset = box.Center - anchor.Center;
                    double distance = offset.X * offset.X + offset.Y * offset.Y;
                    if (overlap < minimumOverlap || overlap < bestOverlap ||
                        (overlap == bestOverlap && distance >= bestDistance)) continue;
                    if (HasCollision(box, owner, obstacles)) continue;
                    if (distance == 0) return box;
                    best = box;
                    bestOverlap = overlap;
                    bestDistance = distance;
                }
            }
            if (best is not null) break;
        }
        return best;

        static int InitAxis(Span<double> axis, double start, double end, double length, double low, double high)
        {
            axis[0] = (start + end - length) / 2;
            axis[1] = start;
            axis[2] = end - length;
            axis[3] = low;
            axis[4] = high;
            axis[5] = start - length * 0.65;
            axis[6] = end - length * 0.35;
            return 7;
        }

        static void AddEdges(Rect obstacle, Rect anchor, Size size, Span<double> xs, Span<double> ys,
            ref int nx, ref int ny)
        {
            if (obstacle.Width <= 0 || obstacle.Height <= 0 || obstacle.Left >= anchor.Right + size.Width ||
                obstacle.Right <= anchor.Left - size.Width || obstacle.Top >= anchor.Bottom + size.Height ||
                obstacle.Bottom <= anchor.Top - size.Height) return;
            if (obstacle.Left > anchor.Left) Add(xs, ref nx, obstacle.Left - size.Width);
            if (obstacle.Right < anchor.Right) Add(xs, ref nx, obstacle.Right);
            if (obstacle.Top > anchor.Top) Add(ys, ref ny, obstacle.Top - size.Height);
            if (obstacle.Bottom < anchor.Bottom) Add(ys, ref ny, obstacle.Bottom);

            static void Add(Span<double> axis, ref int count, double value)
            {
                if (count < axis.Length && !axis[..count].Contains(value)) axis[count++] = value;
            }
        }
    }

    private Rect[] ChooseTextBounds(Rect image)
    {
        var bounds = new Rect[_regions.Length];
        for (int i = 0; i < bounds.Length; i++)
        {
            MangaTranslationOverlayRegion region = _regions[i];
            Rect source = region.Bounds.Intersect(image);
            bounds[i] = source;
            Rect? wide = ValidateCandidate(region.SafeTextBounds, image, source);
            Rect? balanced = ValidateCandidate(region.BalancedTextBounds, image, source);
            bounds[i] = wide ?? balanced ?? source;
            if (wide is { } first && balanced is { } second && first != second)
            {
                RegionLayout? wideLayout = CreateLayout(first, region.Translation);
                RegionLayout? balancedLayout = CreateLayout(second, region.Translation);
                if (balancedLayout is not null && (wideLayout is null || balancedLayout.FontSize > wideLayout.FontSize + 0.25))
                {
                    bounds[i] = second;
                    _layouts[i] = balancedLayout;
                }
                else _layouts[i] = wideLayout;
            }
        }

        for (int i = 0; i < bounds.Length; i++)
        {
            for (int j = i + 1; j < bounds.Length; j++)
            {
                Rect overlap = bounds[i].Intersect(bounds[j]);
                if (overlap.Width <= 0 || overlap.Height <= 0) continue;
                Rect first = _regions[i].Bounds.Intersect(image);
                Rect second = _regions[j].Bounds.Intersect(image);
                if (first.Top < second.Bottom && second.Top < first.Bottom &&
                    (first.Right <= second.Left || second.Right <= first.Left) &&
                    first.Height > first.Width && second.Height > second.Width)
                {
                    // 同泡竖列共用一段留白。按每列的实际句长与可用高度分配，
                    // 两边原字框都保留，不能向较短的内容借走它的遮罩区域。
                    int leftIndex = first.Right <= second.Left ? i : j;
                    int rightIndex = leftIndex == i ? j : i;
                    Rect a = bounds[leftIndex], b = bounds[rightIndex];
                    double leftEdge = _regions[leftIndex].Bounds.Right;
                    double rightEdge = _regions[rightIndex].Bounds.Left;
                    double leftDemand = Math.Max(1, _regions[leftIndex].Translation.Length) / a.Height;
                    double rightDemand = Math.Max(1, _regions[rightIndex].Translation.Length) / b.Height;
                    double share = leftDemand / (leftDemand + rightDemand);
                    double split = Math.Clamp(a.Left + (b.Right - a.Left) * share, leftEdge, rightEdge);
                    bounds[leftIndex] = ClipAtX(a, split, true);
                    bounds[rightIndex] = ClipAtX(b, split, false);
                    continue;
                }
                Rect? left = SpaceBeside(bounds[i], first, second, bounds[j]);
                Rect? right = SpaceBeside(bounds[j], second, first, bounds[i]);
                bounds[i] = left ?? first;
                bounds[j] = right ?? second;
                overlap = bounds[i].Intersect(bounds[j]);
                if (overlap.Width > 0 && overlap.Height > 0)
                {
                    // 两区选择了不同的分隔轴时，用同一轴切开共享空间。
                    if (first.Right <= second.Left || second.Right <= first.Left)
                    {
                        double split = first.Right <= second.Left
                            ? (first.Right + second.Left) / 2 : (second.Right + first.Left) / 2;
                        bounds[i] = ClipAtX(bounds[i], split, first.Center.X < split);
                        bounds[j] = ClipAtX(bounds[j], split, second.Center.X < split);
                    }
                    else if (first.Bottom <= second.Top || second.Bottom <= first.Top)
                    {
                        double split = first.Bottom <= second.Top
                            ? (first.Bottom + second.Top) / 2 : (second.Bottom + first.Top) / 2;
                        bounds[i] = ClipAtY(bounds[i], split, first.Center.Y < split);
                        bounds[j] = ClipAtY(bounds[j], split, second.Center.Y < split);
                    }
                }
            }
        }
        return bounds;
    }

    private static Rect? ValidateCandidate(Rect? candidate, Rect image, Rect source) =>
        candidate is { Width: >= 3, Height: >= 3 } rect && image.Contains(rect) && rect.Intersects(source) ? rect : null;

    internal static Rect? SpaceBeside(Rect area, Rect source, Rect obstacle, Rect? shared = null)
    {
        Rect overlap = area.Intersect(shared ?? obstacle);
        if (overlap.Width <= 0 || overlap.Height <= 0) return area;

        Rect best = default;
        void Consider(Rect candidate)
        {
            if (candidate.Width >= 3 && candidate.Height >= 3 && candidate.Contains(source.Center) &&
                candidate.Width * candidate.Height > best.Width * best.Height)
                best = candidate;
        }

        if (source.Right <= obstacle.Left)
            Consider(ClipAtX(area, shared is null ? obstacle.Left : (source.Right + obstacle.Left) / 2, keepLeft: true));
        if (source.Left >= obstacle.Right)
            Consider(ClipAtX(area, shared is null ? obstacle.Right : (source.Left + obstacle.Right) / 2, keepLeft: false));
        if (source.Bottom <= obstacle.Top)
            Consider(ClipAtY(area, shared is null ? obstacle.Top : (source.Bottom + obstacle.Top) / 2, keepTop: true));
        if (source.Top >= obstacle.Bottom)
            Consider(ClipAtY(area, shared is null ? obstacle.Bottom : (source.Top + obstacle.Bottom) / 2, keepTop: false));

        return best.Width > 0 ? best : null;
    }

    private static Rect ClipAtX(Rect rect, double split, bool keepLeft)
    {
        double edge = Math.Clamp(split, rect.Left, rect.Right);
        return keepLeft ? new Rect(rect.Left, rect.Top, edge - rect.Left, rect.Height)
            : new Rect(edge, rect.Top, rect.Right - edge, rect.Height);
    }

    private static Rect ClipAtY(Rect rect, double split, bool keepTop)
    {
        double edge = Math.Clamp(split, rect.Top, rect.Bottom);
        return keepTop ? new Rect(rect.Left, rect.Top, rect.Width, edge - rect.Top)
            : new Rect(rect.Left, edge, rect.Width, rect.Bottom - edge);
    }

    private static Rect TextArea(Rect bounds)
    {
        double padding = Math.Clamp(Math.Min(bounds.Width, bounds.Height) * 0.08, 0.4, 6);
        return bounds.Deflate(new Thickness(padding));
    }

    private RegionLayout? CreateLayout(Rect bounds, string translation)
    {
        if (bounds.Width < 3 || bounds.Height < 3 || string.IsNullOrWhiteSpace(translation)) return null;
        string text = translation.Trim();
        if (!FitsTextBudget(text)) return null;

        Rect inner = TextArea(bounds);
        double maximum = Math.Min(inner.Width, inner.Height);
        if (maximum < 1) return null;
        // 保留二分搜索最后一次能完整排下的真实字形，避免再测一遍同一字号。
        double minimum = 1;
        FormattedText? best = TryFit(maximum);
        if (best is not null) minimum = maximum;
        for (int attempt = 0; attempt < 12 && maximum - minimum > 0.2; attempt++)
        {
            double middle = (minimum + maximum) / 2;
            if (TryFit(middle) is { } fit)
            {
                minimum = middle;
                best = fit;
            }
            else maximum = middle;
        }

        best ??= TryFit(minimum);
        if (best is null) return null;
        // 长窄泡若只按横排测量，会把顶部、底部大量可用高度让给行间留白。
        // 用完整方格估算候选，仅为有明显增益的那个尺寸测一次实际墨迹。
        if (bounds.Height >= bounds.Width * 2 && _culture.TwoLetterISOLanguageName == "zh" &&
            CanSetInColumns(text))
        {
            double candidate = 0;
            for (int columns = 1; columns * columns <= text.Length; columns++)
            {
                int rows = (text.Length + columns - 1) / columns;
                double size = Math.Min(bounds.Width / (columns + 0.12), bounds.Height / (rows * 1.06));
                candidate = Math.Max(candidate, size);
            }
            if (candidate > minimum * 1.05 && FitInk(bounds, text, candidate) is { } vertical)
                return vertical;
        }
        var origin = new Point(inner.X, inner.Y + (inner.Height - best.Height) / 2);
        return new RegionLayout(bounds, best, origin, minimum);

        FormattedText? TryFit(double size)
        {
            FormattedText probe = CreateText(text, size, inner.Width);
            return probe.Height <= inner.Height && probe.Width <= inner.Width ? probe : null;
        }
    }

    private FormattedText CreateText(string text, double size, double width) =>
        new(text, _culture, TextFlowDirection, _typeface, size, Brushes.Black)
        {
            MaxTextWidth = width,
            TextAlignment = TextAlignment.Center,
        };

    private static bool FitsTextBudget(ReadOnlySpan<char> text, int maximum = MaximumTextElements)
    {
        int length = 0;
        for (int i = 0; i < maximum && length < text.Length; i++)
            length += StringInfo.GetNextTextElementLength(text[length..]);
        return length == text.Length;
    }

    private sealed record CaptionLayout(Size Size, FormattedText Text)
    {
        public bool Compact { get; init; }
    }
    private readonly record struct CaptionCache(Size Space, double Width, CaptionLayout[] Layouts);

    private sealed class RegionLayout(Rect bounds, FormattedText text, Point origin, double fontSize)
    {
        private Geometry? _outline;
        private Pen? _pen;
        private Rect? _inkBounds;
        public Rect Bounds { get; } = bounds;
        public double FontSize { get; } = fontSize;
        public double ReferenceSize { get; set; } = double.PositiveInfinity;

        public void PrepareOutline()
        {
            _outline = text.BuildGeometry(origin);
            _pen = new Pen(Brushes.White, FontSize * 0.14, lineJoin: PenLineJoin.Round);
        }

        public bool HasVisibleInk(Rect visible, double largestScale, double displayScale)
        {
            if (visible.Contains(Bounds)) return true;
            // 平移后可能只剩气泡边缘。按与绘制相同的限字号变换检查字形，避免只画遮罩。
            Rect ink = _inkBounds ??= (_outline ?? text.BuildGeometry(origin))?.Bounds ?? default(Rect);
            if (TextTransform(largestScale, displayScale) is { } transform) ink = ink.TransformToAABB(transform);
            return ink.Intersects(visible.Intersect(Bounds));
        }

        private Matrix? TextTransform(double largestScale, double displayScale)
        {
            double size = FontSize * largestScale;
            // 底图尺寸取整时两轴缩放可能略异，按较小一轴保证 12 DIP，按较大一轴限制 48 DIP。
            double minimum = MinimumDisplayFontSize * largestScale / displayScale;
            double limit = Math.Min(MaximumDisplayFontSize, Math.Max(ReferenceSize * largestScale, minimum));
            if (size <= limit) return null;
            // 大气泡或放大阅读时保留已测量的换行和中心，只限制最终字高。
            double scale = limit / size;
            Point center = Bounds.Center;
            return new Matrix(scale, 0, 0, scale, center.X * (1 - scale), center.Y * (1 - scale));
        }

        public void Draw(DrawingContext context, double largestScale, double displayScale)
        {
            using var clip = context.PushClip(Bounds);
            if (TextTransform(largestScale, displayScale) is not { } transform)
            {
                DrawText(context);
                return;
            }
            using var limit = context.PushTransform(transform);
            DrawText(context);
        }

        private void DrawText(DrawingContext context)
        {
            if (_outline is not null) context.DrawGeometry(Brushes.White, _pen, _outline);
            context.DrawText(text, origin);
        }
    }
}
