using System.Runtime.InteropServices;

namespace EhViewerForPc.Services;

internal sealed unsafe partial class MangaOcrOrt
{
    // OrtDmlApi::SessionOptionsAppendExecutionProvider_DML，见随包 ORT 1.23.0 的 dml_provider_factory.h。
    private const int AppendDirectMl = 0;
    private DirectMlAdapter? _adapter;

    private void ConfigureDirectMl(nint options)
    {
        Check(((delegate* unmanaged<nint, nint>)At(Slot.DisableMemPattern))(options));
        fixed (byte* key = "session.disable_cpu_ep_fallback\0"u8)
        fixed (byte* value = "1\0"u8)
            Check(((delegate* unmanaged<nint, byte*, byte*, nint>)At(Slot.AddSessionConfigEntry))(options, key, value));

        nint* dmlApi = null;
        fixed (byte* name = "DML\0"u8)
            CheckDevice(((delegate* unmanaged<byte*, uint, nint**, nint>)At(Slot.GetExecutionProviderApi))(
                name, ApiVersion, &dmlApi), initializingDirectMl: true);
        if (dmlApi == null)
            throw new MangaGpuException(MangaGpuFailure.Unavailable, "无法获取 DirectML 推理接口。");

        _adapter ??= SelectDirectMlAdapter();
        CheckDevice(((delegate* unmanaged<nint, int, nint>)dmlApi[AppendDirectMl])(
            options, _adapter.Ordinal), initializingDirectMl: true);
    }

    private static nint LoadDirectMl(string directory)
    {
        string path = Path.Combine(directory, "DirectML.dll");
        if (!File.Exists(path))
            throw new MangaGpuException(MangaGpuFailure.Unavailable, "缺少 DirectML 推理组件。");
        try { return LoadPackagedLibrary(path); }
        catch (DllNotFoundException ex)
        {
            throw new MangaGpuException(MangaGpuFailure.Unavailable, "无法加载 DirectML 推理组件。", ex);
        }
    }

    private void CheckDevice(nint status, bool initializingDirectMl = false)
    {
        try { Check(status); }
        catch (OrtCallException ex) when (_useDirectMl &&
            ClassifyGpuFailure(ex.Code, ex.Message, initializingDirectMl) is { } reason)
        {
            throw new MangaGpuException(reason, "DirectML 推理失败。", ex);
        }
    }

    internal static MangaGpuFailure? ClassifyGpuFailure(int code, string message, bool initializingDirectMl = false)
    {
        const StringComparison match = StringComparison.OrdinalIgnoreCase;
        if (message.Contains("fallback to CPU EP has been explicitly disabled", match) ||
            message.Contains("fallback to the CPU EP has been explicitly disabled", match))
            return MangaGpuFailure.Unavailable;

        bool providerFailure = initializingDirectMl || code == 11 || // ORT_EP_FAIL
            message.Contains("DmlExecutionProvider", match) || message.Contains("DmlFusedNode", match) ||
            message.Contains("\\providers\\dml\\", match) || message.Contains("/providers/dml/", match);
        if (!providerFailure) return null;

        if (message.Contains("0x887a0005", match) || message.Contains("0x887a0006", match) ||
            message.Contains("0x887a0007", match) || message.Contains("0x887a0020", match) ||
            message.Contains("DXGI_ERROR_DEVICE_REMOVED", match) || message.Contains("DXGI_ERROR_DEVICE_RESET", match) ||
            message.Contains("DXGI_ERROR_DEVICE_HUNG", match) || message.Contains("DXGI_ERROR_DRIVER_INTERNAL_ERROR", match))
            return MangaGpuFailure.DeviceLost;
        if (message.Contains("0x8007000e", match) || message.Contains("E_OUTOFMEMORY", match) ||
            message.Contains("out of memory", match)) return MangaGpuFailure.OutOfMemory;
        if (initializingDirectMl || message.Contains("0x887a0004", match) || message.Contains("DXGI_ERROR_UNSUPPORTED", match))
            return MangaGpuFailure.Unavailable;
        return MangaGpuFailure.ExecutionFailed;
    }

    private nint CreateRunOptions(CancellationToken token)
    {
        nint options = 0;
        if (token.CanBeCanceled)
            Check(((delegate* unmanaged<nint*, nint>)At(Slot.CreateRunOptions))(&options));
        return options;
    }

    private CancellationTokenRegistration RegisterTermination(CancellationToken token, nint runOptions) =>
        runOptions == 0 ? default : token.UnsafeRegister(_ =>
        {
            nint status = ((delegate* unmanaged<nint, nint>)At(Slot.RunOptionsSetTerminate))(runOptions);
            Release(Slot.ReleaseStatus, status);
        }, null);

    private void CheckRun(nint status, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            Release(Slot.ReleaseStatus, status);
            token.ThrowIfCancellationRequested();
        }
        CheckDevice(status);
    }

    private sealed class OrtCallException(int code, string message) : InvalidOperationException(message)
    {
        public int Code { get; } = code;
    }
}
