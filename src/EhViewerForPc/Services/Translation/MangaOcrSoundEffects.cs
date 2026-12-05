using System.Numerics;
using System.Text;

namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    internal readonly record struct BubbleRegionEvidence(int? Instance, bool ClearBackground, bool PossibleBubble = false);

    internal static bool IsClearSoundEffect(string text)
    {
        if (text.Length is < 2 or > 16) return false;
        ReadOnlySpan<char> spelling = text.Normalize(NormalizationForm.FormKC).AsSpan().TrimEnd('!');
        Span<char> katakana = stackalloc char[spelling.Length];
        for (int i = 0; i < spelling.Length; i++)
        {
            char value = spelling[i];
            katakana[i] = value is >= 'ぁ' and <= 'ゖ' ? (char)(value + 0x60) : value;
        }

        // 只接受整段拟声拼写。感叹、拟态词、单字和多义的声音词仍需翻译语境。
        ReadOnlySpan<char> sound = katakana;
        return sound is "ガタン" or "ガタンッ" or "ガタガタ" or "ガチャン" or "ガチャンッ" or "ガチャガチャ"
            or "ガシャーン" or "ガシャアン" or "ガシャガシャ" or "バタン" or "バタンッ" or "バキッ"
            or "ピシャッ" or "パキッ" or "パリン" or "パリンッ" or "ドカン" or "ドカーン" or "ドゴォン"
            or "ドスン" or "ドスンッ" or "ズドン" or "ズドーン" or "ゴゴゴ" or "ゴゴゴゴ" or "ギギギ"
            or "カチカチ" or "カタカタ" or "ビリビリ" or "ブォーン" or "ズガン" or "ズガーン"
            || IsLengthenedImpactSound(sound);
    }

    private static bool IsLengthenedImpactSound(ReadOnlySpan<char> sound)
    {
        // 漫画常以小假名或长音拉长撞击声。只接受已知词干，并保留「パン」等多义原文。
        if (sound.EndsWith("ッ", StringComparison.Ordinal)) sound = sound[..^1];
        if (!sound.EndsWith("ン", StringComparison.Ordinal)) return false;

        ReadOnlySpan<char> stem = sound[..^1];
        ReadOnlySpan<char> withoutLongMark = stem.TrimEnd('ー');
        int longMarks = stem.Length - withoutLongMark.Length;
        return longMarks <= 2 && (withoutLongMark is "パァ" or "パア" or "ドカァ" or "ズガァ" or "ガシャァ"
            || longMarks > 0 && withoutLongMark is "パ" or "ドカ" or "ズガ" or "ガシャ");
    }

    internal static void ApplyBubbleObservations(ReadOnlySpan<byte> pixels, int width, int height, int rowBytes,
        List<MangaOcrRegion> regions, MangaOcrObservation[] observations, MangaOcrDetection[] detections,
        ReadOnlySpan<BubbleRegionEvidence> evidence, CancellationToken token)
    {
        var image = new ImagePixels(pixels, width, height, rowBytes, 4);
        for (int i = regions.Count - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            MangaOcrRegion region = regions[i];
            if (region.SourceRegionIds is not [var id]) continue;
            MangaOcrObservation observation = observations[id - 1];
            BubbleRegionEvidence layout = evidence.IsEmpty ? default : evidence[i];
            if (layout.Instance is { } instance)
            {
                regions[i] = region with { BubbleInstanceId = instance };
                observations[id - 1] = observation with { BubbleInstanceId = instance };
                continue;
            }

            bool largeDisplay = !layout.PossibleBubble && observation.DetectionConfidence >= 0.8f &&
                IsLargeDisplayText(observation.Polygon, width, height);
            if ((!layout.ClearBackground && !largeDisplay) || observation.RequiresReview ||
                observation.OriginalDetectionIds is not [var origin] || !IsClearSoundEffect(region.Text)) continue;

            int thickness = Math.Min(region.Width, region.Height);
            int margin = layout.ClearBackground ? Math.Max(8, thickness / 2) : Math.Max(3, thickness / 5);
            if (!IsIsolated(region, origin, detections, margin) ||
                !layout.ClearBackground && !HasSurroundingArtwork(image, observation.Polygon) ||
                MeasureBubbleInterior(image, region, token) is not null) continue;

            // 保留原始观察和检测位置，避免音效参与对白合并、复核或周边译文覆盖。
            observations[id - 1] = observation with { IsOutsideBubbleSoundEffect = true };
            regions.RemoveAt(i);
        }
    }

    private static bool IsLargeDisplayText(ReadOnlySpan<MangaOcrPoint> polygon, int width, int height)
    {
        if (polygon is not [var a, var b, var c, _]) return false;
        Vector2 first = ToVector(b) - ToVector(a);
        Vector2 second = ToVector(c) - ToVector(b);
        Vector2 along = first.LengthSquared() >= second.LengthSquared() ? first : second;
        Vector2 across = along == first ? second : first;
        float length = along.Length();
        float pageShortSide = Math.Min(width, height);
        // 使用源四边形的斜边和相对字号，避免把旋转后变大的轴对齐外框当作字高。
        return length >= pageShortSide * 0.40f && across.Length() >= pageShortSide * 0.10f &&
            MathF.Min(MathF.Abs(along.X), MathF.Abs(along.Y)) >= length * 0.22f;
    }

    private static bool HasSurroundingArtwork(ImagePixels image, ReadOnlySpan<MangaOcrPoint> polygon)
    {
        Vector2 a = ToVector(polygon[0]), b = ToVector(polygon[1]), c = ToVector(polygon[2]), d = ToVector(polygon[3]);
        if (Vector2.DistanceSquared(a, b) < Vector2.DistanceSquared(b, c)) (a, b, c, d) = (b, c, d, a);

        // 两条长边外都应有可见层次。纸白、平坦底色或取样越界时，继续保留原文进行翻译。
        return HasArtwork(a, b, d - a, image) && HasArtwork(d, c, a - d, image);

        static bool HasArtwork(Vector2 start, Vector2 end, Vector2 inward, ImagePixels pixels)
        {
            int dark = 0, minimum = 255, maximum = 0;
            for (int row = 1; row <= 2; row++)
            for (int i = 1; i <= 7; i++)
            {
                Vector2 point = Vector2.Lerp(start, end, i / 8f) - inward * (0.12f * row);
                if (point.X < 0 || point.Y < 0 || point.X >= pixels.Width || point.Y >= pixels.Height) continue;
                int gray = pixels.Sample(point.X, point.Y).Gray;
                if (gray < BubblePaperBrightness) dark++;
                minimum = Math.Min(minimum, gray);
                maximum = Math.Max(maximum, gray);
            }
            return dark >= 2 && maximum - minimum >= 36;
        }
    }

    private static Vector2 ToVector(MangaOcrPoint point) => new(point.X, point.Y);

    private static bool IsIsolated(MangaOcrRegion region, int origin, MangaOcrDetection[] detections, int margin)
    {
        foreach (MangaOcrDetection detection in detections)
        {
            if (detection.Id == origin) continue;
            var polygon = detection.Polygon;
            if (polygon.Max(static point => point.X) >= region.X - margin &&
                polygon.Min(static point => point.X) <= region.X + region.Width + margin &&
                polygon.Max(static point => point.Y) >= region.Y - margin &&
                polygon.Min(static point => point.Y) <= region.Y + region.Height + margin) return false;
        }
        return true;
    }
}
