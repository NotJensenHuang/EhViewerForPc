using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class PaddleOcrVlNativeTests
{
    [Theory]
    [InlineData("load_tensors: offloaded 19/19 layers to GPU", 19)]
    [InlineData("load_tensors: offloaded 33/33 layers to GPU", 33)]
    [InlineData("load_tensors: offloaded 18/19 layers to GPU", 0)]
    [InlineData("load_tensors: offloaded 0/0 layers to GPU", 0)]
    public void VulkanPlacementRequiresAllModelLayers(string log, int expected) =>
        Assert.Equal(expected, LlamaNative.ReadFullyOffloadedLayers(log));

    [Theory]
    [InlineData("load_tensors:      Vulkan0 model buffer size =   890.13 MiB", "Vulkan0", true)]
    [InlineData("load_tensors:      Vulkan2 model buffer size =   890.13 MiB", "Vulkan2", true)]
    [InlineData("load_tensors:  Vulkan_Host model buffer size =   102.00 MiB", "Vulkan0", false)]
    [InlineData("load_tensors:      Vulkan0 model buffer size =     0.00 MiB", "Vulkan0", false)]
    [InlineData("load_tensors:      Vulkan0 model buffer size =   890.13 MiB", "Vulkan2", false)]
    public void VulkanPlacementRequiresTheSelectedDevicesActualModelBuffer(string log, string deviceName, bool expected) =>
        Assert.Equal(expected, LlamaNative.HasVulkanModelBuffer(log, deviceName));

    [Fact]
    public void VulkanFailuresRequireNativeGpuEvidence()
    {
        Assert.Equal(MangaGpuFailure.OutOfMemory, LlamaNative.ClassifyVulkanError(
            "ggml_gallocr_reserve_n_impl: failed to allocate Vulkan0 buffer of size 2048", "Vulkan0"));
        Assert.Equal(MangaGpuFailure.DeviceLost, LlamaNative.ClassifyVulkanError(
            "ggml_vulkan: device lost on NVIDIA", "Vulkan0"));
        Assert.Null(LlamaNative.ClassifyVulkanError(
            "ggml_gallocr_reserve_n_impl: failed to allocate Vulkan_Host buffer of size 2048", "Vulkan0"));
        Assert.Null(LlamaNative.ClassifyVulkanError("decode: could not reserve space for batch with 10 outputs", "Vulkan0"));
        Assert.Null(LlamaNative.ClassifyVulkanError("error loading model: unknown model architecture", "Vulkan0"));
    }

    [Theory]
    [InlineData("  今日は…\nそうかな？  ", "今日は…\nそうかな？")]
    [InlineData("本当<rt>ほんとう</rt>に\n大丈夫<rt>だいじょうぶ</rt>?", "本当に\n大丈夫?")]
    [InlineData("<ruby><rb>僕</rb><rp>(</rp><rt>ぼく</rt><rp>)</rp></ruby>と<ruby>君<rt>きみ</rt></ruby>", "僕と君")]
    [InlineData("彼<rt>かれ</rt>と<3", "彼と<3")]
    [InlineData("東京<rt>とうきょう…", "東京<rt>とうきょう…")]
    [InlineData("<rt>ふりがな</rt>", "")]
    public void RubyReadingsDoNotPolluteDialogue(string input, string expected) =>
        Assert.Equal(expected, MangaOcr.StripRubyAnnotations(input));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void RepetitionGuardKeepsShortCriesButStopsSustainedTokenLoops(int period)
    {
        int[] tokens = Enumerable.Range(0, 128).Select(index => index % period).ToArray();
        Assert.False(PaddleOcrVlRecognizer.HasRepetitionLoop(tokens.AsSpan(0, 32)));
        Assert.True(PaddleOcrVlRecognizer.HasRepetitionLoop(tokens));
        tokens[^3] = 999;
        Assert.False(PaddleOcrVlRecognizer.HasRepetitionLoop(tokens));
    }

    [Fact]
    public void MissingModelIsReportedBeforeLoadingNativeRuntime()
    {
        string unavailable = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var failure = Assert.Throws<MangaTranslationException>(() =>
            new PaddleOcrVlRecognizer(unavailable, unavailable, useGpu: false, CancellationToken.None));

        Assert.True(failure.RequiresSetup);
    }

    [Fact]
    public void CancellationTakesPrecedenceOverMissingModel()
    {
        string unavailable = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var token = new CancellationToken(canceled: true);

        var failure = Assert.Throws<OperationCanceledException>(() =>
            new PaddleOcrVlRecognizer(unavailable, unavailable, useGpu: false, token));

        Assert.Equal(token, failure.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeContextCanRecognizeAgainAfterCancellation(bool useGpu)
    {
        string? root = Environment.GetEnvironmentVariable("EHVIEWER_PADDLEOCR_NATIVE_FIXTURE");
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.Is64BitProcess && !string.IsNullOrEmpty(root),
            "需要 Windows x64 和 EHVIEWER_PADDLEOCR_NATIVE_FIXTURE 指向已校验的 PaddleOCR-VL 测试目录。");
        if (useGpu)
            Assert.SkipUnless(Environment.GetEnvironmentVariable("EHVIEWER_PADDLEOCR_NATIVE_VULKAN") == "1",
                "运行 Vulkan 实测需要 EHVIEWER_PADDLEOCR_NATIVE_VULKAN=1。");

        // 290 × 40 的 05-01 合成框，紧密 RGB，由 OCR 基准样本转换。
        byte[] rgb = File.ReadAllBytes(Path.Combine(root!, "05-01.rgb"));
        using var recognizer = new PaddleOcrVlRecognizer(
            Path.Combine(root!, MangaOcrModel.Current.DirectoryName), Path.Combine(root!, "prepared-native"),
            useGpu, CancellationToken.None);
        Assert.Equal(useGpu ? "Vulkan" : "CPU", recognizer.Provider);
        if (useGpu) Assert.False(string.IsNullOrWhiteSpace(recognizer.GpuName));
        else Assert.Null(recognizer.GpuName);

        using var pending = new CancellationTokenSource();
        pending.CancelAfter(TimeSpan.FromMilliseconds(1));
        Assert.Throws<OperationCanceledException>(() => recognizer.Recognize(rgb, 290, 40, pending.Token));

        var first = recognizer.Recognize(rgb, 290, 40, CancellationToken.None);
        var second = recognizer.Recognize(rgb, 290, 40, CancellationToken.None);
        Assert.Equal(new PaddleOcrVlReading("扉を開けないでね", Truncated: false), first);
        Assert.Equal(first, second);
        Assert.Throws<ArgumentException>(() => recognizer.Recognize(rgb, 289, 40, CancellationToken.None));
        recognizer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => recognizer.Recognize(rgb, 290, 40, CancellationToken.None));
    }

    [Fact]
    public void ForcedCpuDoesNotInheritTheRegisteredVulkanDevice()
    {
        string? root = Environment.GetEnvironmentVariable("EHVIEWER_PADDLEOCR_NATIVE_FIXTURE");
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.Is64BitProcess && !string.IsNullOrEmpty(root) &&
            Environment.GetEnvironmentVariable("EHVIEWER_PADDLEOCR_NATIVE_VULKAN") == "1",
            "需要包含两套 GGUF 权重的测试目录及 EHVIEWER_PADDLEOCR_NATIVE_VULKAN=1。");
        var option = MangaTranslationModelOption.Find(MangaTranslationModelOption.HyMangaId)!;
        Assert.SkipUnless(File.Exists(Path.Combine(root!, option.FileName)), "测试目录没有已校验的 Hy-MT2 GGUF。");

        string ocrModel = Path.Combine(root!, MangaOcrModel.Current.DirectoryName);
        string runtime = Path.Combine(root!, "prepared-native");
        byte[] rgb = File.ReadAllBytes(Path.Combine(root!, "05-01.rgb"));
        CancellationToken token = TestContext.Current.CancellationToken;
        using var gpu = new PaddleOcrVlRecognizer(ocrModel, runtime, useGpu: true, token);
        using var gpuTranslator = LocalGgufTranslator.Load(runtime, root!, option, useGpu: true, token);
        using var cpu = new PaddleOcrVlRecognizer(ocrModel, runtime, useGpu: false, token);
        using var cpuTranslator = LocalGgufTranslator.Load(runtime, root!, option, useGpu: false, token);

        Assert.Equal("Vulkan", gpu.Provider);
        Assert.Equal(gpu.GpuName, gpuTranslator.GpuName);
        Assert.True(gpuTranslator.OffloadedLayers > 0);
        Assert.Equal("CPU", cpu.Provider);
        Assert.Equal("CPU", cpuTranslator.Device);
        Assert.Null(cpu.GpuName);
        Assert.Null(cpuTranslator.GpuName);
        Assert.Equal(0, cpuTranslator.OffloadedLayers);

        var expected = new PaddleOcrVlReading("扉を開けないでね", Truncated: false);
        Assert.Equal(expected, cpu.Recognize(rgb, 290, 40, token));
        Assert.Equal(expected, gpu.Recognize(rgb, 290, 40, token));
        Assert.False(string.IsNullOrWhiteSpace(cpuTranslator.Translate(expected.Text, "", token)));
        Assert.False(string.IsNullOrWhiteSpace(gpuTranslator.Translate(expected.Text, "", token)));
    }
}
