using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class JMangaNativeTests
{
    [Fact]
    public void ClassifiesDirectMlFailureWithoutTreatingInvalidModelOrTensorAsGpuFailure()
    {
        Assert.Equal(MangaGpuFailure.Unavailable, MangaOcrOrt.ClassifyGpuFailure(1,
            "This session contains graph nodes that are assigned to the default CPU EP, but fallback to CPU EP has been explicitly disabled by the user."));
        Assert.Equal(MangaGpuFailure.OutOfMemory, MangaOcrOrt.ClassifyGpuFailure(11, "DmlFusedNode: 0x8007000e"));
        Assert.Equal(MangaGpuFailure.DeviceLost, MangaOcrOrt.ClassifyGpuFailure(6, "DmlFusedNode: DXGI_ERROR_DEVICE_REMOVED"));
        Assert.Equal(MangaGpuFailure.ExecutionFailed, MangaOcrOrt.ClassifyGpuFailure(6, @"providers\dml\DmlExecutionProvider.cpp"));
        Assert.Null(MangaOcrOrt.ClassifyGpuFailure(7, "Protobuf parsing failed."));
        Assert.Null(MangaOcrOrt.ClassifyGpuFailure(2, "Got invalid dimensions for input: x"));
    }

    [Fact]
    public void NativeJmangaRunsBothGraphsOnDirectMlWithSameTranslationsAndLengthLimit()
    {
        string? runtime = Environment.GetEnvironmentVariable("EHVIEWER_JMANGA_NATIVE_RUNTIME");
        string? models = Environment.GetEnvironmentVariable("EHVIEWER_JMANGA_NATIVE_MODELS");
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.Is64BitProcess && !string.IsNullOrWhiteSpace(runtime) &&
            !string.IsNullOrWhiteSpace(models), "需要 Windows x64、本地原生运行库和已校验的 JManga 权重。");
        string jmanga = Path.Combine(models!, "jmanga-v1");
        CancellationToken token = TestContext.Current.CancellationToken;
        using var cpu = JMangaTranslator.Load(runtime!, jmanga, useGpu: false, token);
        using var gpu = JMangaTranslator.Load(runtime!, jmanga, useGpu: true, token);
        Assert.Equal(JMangaTranslator.Provider, cpu.ExecutionProvider);
        Assert.Null(cpu.GpuName);
        Assert.Null(gpu.ExecutionProvider);
        Assert.Null(gpu.GpuName);

        foreach (string source in new[] { "あ", "そこで待ってて。すぐ戻るから。", "ほんとに……？\nそんなことってある？" })
        {
            Assert.Equal(cpu.Translate(source, token), gpu.Translate(source, token));
            Assert.Equal(MangaOcrOrt.Provider, gpu.ExecutionProvider);
            Assert.False(string.IsNullOrWhiteSpace(gpu.GpuName));
        }

        string nearLimit = string.Concat(Enumerable.Repeat("冒険者は王都へ向かった。次の町で友達に会おう。", 10));
        Assert.Equal(cpu.Translate(nearLimit, token), gpu.Translate(nearLimit, token));
        var canceled = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => gpu.Translate(nearLimit, canceled));
        Assert.Equal(cpu.Translate("助けて！", token), gpu.Translate("助けて！", token));
        string overLimit = string.Concat(Enumerable.Repeat(nearLimit, 2));
        Assert.Throws<MangaTranslationRegionLimitException>(() => gpu.Translate(overLimit, token));
    }
}
