using System.Text;

namespace EhViewerForPc.Services;

internal static partial class MangaOcr
{
    internal readonly record struct BubbleRegionEvidence(int? Instance, bool ClearBackground);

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
            or "カチカチ" or "カタカタ" or "ビリビリ" or "ブォーン" or "ズガン" or "ズガーン";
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
            if (evidence[i].Instance is { } instance)
            {
                regions[i] = region with { BubbleInstanceId = instance };
                observations[id - 1] = observation with { BubbleInstanceId = instance };
            }
            else if (evidence[i].ClearBackground && !observation.RequiresReview && IsClearSoundEffect(region.Text) &&
                observation.OriginalDetectionIds is [var origin] && IsIsolated(region, origin, detections) &&
                MeasureBubbleInterior(image, region, token) is null)
            {
                // 保留原始观察和检测位置，避免音效参与对白合并、复核或周边译文覆盖。
                observations[id - 1] = observation with { IsOutsideBubbleSoundEffect = true };
                regions.RemoveAt(i);
            }
        }
    }

    private static bool IsIsolated(MangaOcrRegion region, int origin, MangaOcrDetection[] detections)
    {
        int margin = Math.Max(8, Math.Min(region.Width, region.Height) / 2);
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
