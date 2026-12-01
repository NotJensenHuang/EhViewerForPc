namespace EhViewerForPc.Services;

public sealed record MangaTranslationModelOption(string Id, string Name, string FileName, long Bytes)
{
    internal const string QwenContextId = "qwen3-4b-context";
    internal const string JMangaId = "jmanga-fast-v1";
    internal const string JMangaDirectory = "jmanga-v1";
    internal const string HyMangaId = "hy-mt2-manga-zh-hans";
    internal bool UsesCpu => Id == JMangaId;
    internal bool SupportsSceneContext => Id == QwenContextId;

    public static IReadOnlyList<MangaTranslationModelOption> Choices { get; } = Array.AsReadOnly<MangaTranslationModelOption>(
    [
        new(JMangaId, "JMangaTranslator-Fast v1 · CPU · 约 1.55 GB", JMangaDirectory + "/onnx/encoder_fp32.onnx", 1_294_638_243),
        new(HyMangaId, "Hy-MT2 漫画日中微调（试用）· 约 1.13 GB", "manga-zh-Hans-v1-Q4_K_M.gguf", 1_133_080_416),
    ]);

    // 历史评测只读取预先取得的权重，应用内不会准备这些模型。
    internal static IReadOnlyList<MangaTranslationModelOption> EvaluationOnly { get; } = Array.AsReadOnly<MangaTranslationModelOption>(
    [
        new(QwenContextId, "Qwen3 4B 语境翻译", "Qwen3-4B-Q4_K_M.gguf", 2_497_280_256),
        new("qwen2.5-7b-ja2zh", "Qwen2.5 7B 日中字幕微调", "qwen2.5-7b-ja2zh-q4_k_m.gguf", 4_683_073_440),
        new("qwen3-4b-ja2zh-eval", "Qwen3 4B 日中字幕微调", "qwen3-4b-ja2zh-q4_k_m.gguf", 2_497_278_784),
        new("qwen3-8b-ja2zh-eval", "Qwen3 8B 日中字幕微调", "qwen3-8b-ja2zh-q4_k_m.gguf", 5_027_783_392),
    ]);

    internal static MangaTranslationModelOption? FindForEvaluation(string? id) =>
        Find(id) ?? EvaluationOnly.FirstOrDefault(model => model.Id == id);


    internal static MangaTranslationModelOption? Find(string? id) => Choices.FirstOrDefault(model => model.Id == id);
}

internal sealed record MangaTranslationPreferences(string? ModelDirectory, MangaTranslationModelOption? Model);
