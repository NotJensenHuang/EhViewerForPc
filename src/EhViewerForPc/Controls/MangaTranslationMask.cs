using Avalonia;
using Avalonia.Media;
using EhViewerForPc.Services;

namespace EhViewerForPc.Controls;

/// <summary>按 OCR 的原页四边形遮住原字，倾斜文字的外接矩形只用于粗筛。</summary>
internal sealed class MangaTranslationMask(Rect bounds, MangaOcrPoint[] polygon)
{
    private readonly bool _rectangular = IsAxisAligned(polygon);
    private StreamGeometry? _geometry;
    public Rect Bounds { get; } = bounds;
    private ReadOnlySpan<MangaOcrPoint> Vertices => polygon;

    // 保留来源和避让关系，只对最终要绘制和计入白底预算的四边形去重。
    public static MangaTranslationMask[] RemoveContained(MangaTranslationMask[] masks)
    {
        List<MangaTranslationMask>? kept = null;
        for (int i = 0; i < masks.Length; i++)
        {
            bool covered = false;
            for (int j = 0; j < masks.Length; j++)
            {
                if (i == j || !masks[j].Contains(masks[i])) continue;
                if (j > i && masks[i].Contains(masks[j])) continue; // 相同四边形保留第一个。
                covered = true;
                break;
            }
            if (!covered) kept?.Add(masks[i]);
            else if (kept is null)
            {
                kept = new List<MangaTranslationMask>(masks.Length - 1);
                for (int k = 0; k < i; k++) kept.Add(masks[k]);
            }
        }
        return kept?.ToArray() ?? masks;
    }

    private bool Contains(MangaTranslationMask other)
    {
        if (!Bounds.Contains(other.Bounds)) return false;
        if (_rectangular) return true;
        foreach (MangaOcrPoint point in other.Vertices)
            if (!ContainsPoint(new Point(point.X, point.Y))) return false;
        return true;
    }

    private static bool IsAxisAligned(MangaOcrPoint[] points)
    {
        MangaOcrPoint previous = points[^1];
        foreach (MangaOcrPoint current in points)
        {
            if (current.X != previous.X && current.Y != previous.Y) return false;
            previous = current;
        }
        return true;
    }

    public bool Contains(Rect rect)
    {
        if (!Bounds.Contains(rect)) return false;
        if (_rectangular) return true;
        // 检测框是有序凸四边形。复核框的四个角都在内部时，才可以不为它预留位置。
        return ContainsPoint(rect.TopLeft) && ContainsPoint(rect.TopRight) &&
            ContainsPoint(rect.BottomLeft) && ContainsPoint(rect.BottomRight);
    }

    private bool ContainsPoint(Point point)
    {
        bool positive = false;
        bool negative = false;
        MangaOcrPoint previous = polygon[^1];
        foreach (MangaOcrPoint current in polygon)
        {
            double cross = (current.X - previous.X) * (point.Y - previous.Y) -
                (current.Y - previous.Y) * (point.X - previous.X);
            positive |= cross > 0;
            negative |= cross < 0;
            if (positive && negative) return false;
            previous = current;
        }
        return positive || negative;
    }

    public void Draw(DrawingContext context, Rect cover)
    {
        Rect clipped = Bounds.Intersect(cover);
        if (clipped.Width <= 0 || clipped.Height <= 0) return;
        if (_rectangular)
        {
            context.FillRectangle(Brushes.White, clipped);
            return;
        }

        if (_geometry is null)
        {
            var shape = new StreamGeometry();
            using (StreamGeometryContext path = shape.Open())
            {
                path.BeginFigure(new Point(polygon[0].X, polygon[0].Y), isFilled: true);
                for (int i = 1; i < polygon.Length; i++)
                    path.LineTo(new Point(polygon[i].X, polygon[i].Y));
                path.EndFigure(true);
            }
            _geometry = shape;
        }
        using var clip = context.PushClip(clipped);
        context.DrawGeometry(Brushes.White, null, _geometry);
    }
}
