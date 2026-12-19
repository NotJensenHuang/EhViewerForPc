using System.Text.Json.Serialization;

namespace EhViewerForPc.Services;

internal enum MangaParallelText { None, Japanese, Chinese }

// 像素坐标对应应用方向校正后的输入，区块已经按阅读顺序排列。
internal sealed record MangaOcrRegion(int X, int Y, int Width, int Height, string Text)
{
    public int[] SourceRegionIds { get; init; } = [];
    public int? BubbleInstanceId { get; init; }
    public MangaParallelText ParallelText { get; init; }
    public MangaOcrLayoutBounds? BubbleInterior { get; init; }
    public MangaOcrLayoutBounds? BalancedBubbleInterior { get; init; }
    public MangaOcrPaper? Paper { get; init; }
}

internal sealed record MangaOcrLayoutBounds(int X, int Y, int Width, int Height);
internal sealed record MangaOcrPaper(MangaOcrLayoutBounds Bounds, byte Gray)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Rgb { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MangaOcrLayoutBounds[]? Obstacles { get; init; }
}

internal readonly record struct MangaOcrPoint(float X, float Y);

internal sealed record MangaOcrDetection(int Id, MangaOcrPoint[] Polygon, float Confidence);

internal enum MangaOcrDirection { Horizontal, Vertical, Inclined }
internal enum MangaOcrReview { None, NoText, Truncated }

internal sealed record MangaOcrObservation(int Id, MangaOcrPoint[] Polygon, float DetectionConfidence,
    string Text, MangaOcrDirection Direction, MangaOcrReview Review)
{
    public int[] OriginalDetectionIds { get; init; } = [];
    public int? BubbleInstanceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsOutsideBubbleSoundEffect { get; init; }

    [JsonIgnore]
    public bool RequiresReview => Review != MangaOcrReview.None;
}

internal sealed record MangaOcrResult(int Width, int Height, IReadOnlyList<MangaOcrRegion> Regions)
{
    public MangaOcrDetection[] RawDetections { get; init; } = [];
    public MangaOcrObservation[] Observations { get; init; } = [];
}
