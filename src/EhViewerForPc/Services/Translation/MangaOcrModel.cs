namespace EhViewerForPc.Services;

// 在进程启动时选定整套文字和视觉权重，安装、回执和原生加载共享同一份规格。
internal sealed record MangaOcrModel(string Id, string Name, string DirectoryName,
    string TextFile, long TextBytes, string VisionFile, long VisionBytes)
{
    internal const string EnvironmentKey = "EHVIEWER_MANGA_OCR_MODEL";

    internal static MangaOcrModel Official { get; } = new("official", "PaddleOCR-VL 1.8", "paddleocr-vl-1.8",
        "PaddleOCR-VL-1.8-GGUF.gguf", 935_768_736, "PaddleOCR-VL-1.8-GGUF-mmproj.gguf", 881_770_560);

    internal static MangaOcrModel Manga { get; } = new("manga-ft-q8", "PaddleOCR-VL 1.8 漫画微调 Q8",
        "paddleocr-vl-1.8-manga-ft", "PaddleOCR-VL-1.8-manga-ft-Q8_0.gguf", 498_309_152,
        "PaddleOCR-VL-1.8-manga-ft-mmproj-BF16.gguf", 881_769_760);

    internal static string? RequestedId { get; } = Environment.GetEnvironmentVariable(EnvironmentKey);
    internal static MangaOcrModel Current { get; } = Select(RequestedId);

    // 仅未指定版本时允许兼容已校验的旧版。未知值沿用历史官方选择，避免误装其他权重。
    internal static MangaOcrModel Select(string? id) =>
        string.IsNullOrWhiteSpace(id) || string.Equals(id.Trim(), Manga.Id, StringComparison.OrdinalIgnoreCase)
            ? Manga : Official;

    internal bool Matches(string name, long bytes) =>
        (bytes == TextBytes && name == DirectoryName + "/" + TextFile) ||
        (bytes == VisionBytes && name == DirectoryName + "/" + VisionFile);
}
