using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EhViewerForPc.Services;

internal sealed unsafe partial class LlamaNative
{
    // 两个日志回调都是进程级。只在 ModelLoadGate 内临时捕获已锁定 b12650 的设备记录。
    internal sealed class GpuDiagnostics : IDisposable
    {
        private readonly LlamaNative _native;
        private readonly MultimodalApi? _vision;
        private readonly nint _previousLog;
        private readonly nint _previousData;
        private readonly GCHandle _handle;
        private readonly bool _checkPlacement;
        private bool _hasDeviceModelBuffer;

        internal int OffloadedLayers { get; private set; }
        internal bool HasDeviceModel => OffloadedLayers > 0 && _hasDeviceModelBuffer;
        internal bool VisionUsedGpu { get; private set; }
        internal MangaGpuFailure? Failure { get; private set; }

        internal GpuDiagnostics(LlamaNative native, MultimodalApi? vision = null, bool checkPlacement = false)
        {
            _native = native;
            _vision = vision;
            _checkPlacement = checkPlacement;
            nint log, data;
            native.GetLog(&log, &data);
            _previousLog = log;
            _previousData = data;
            _handle = GCHandle.Alloc(this);
            nint callback = (nint)(delegate* unmanaged[Cdecl]<int, nint, nint, void>)&Observe;
            nint state = GCHandle.ToIntPtr(_handle);
            native.SetLog(callback, state);
            if (vision is not null) vision.SetLog(callback, state);
        }

        internal Exception LoadError(string message) => Failure is { } failure
            ? new MangaGpuException(failure, message)
            : new MangaTranslationException(message);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void Observe(int level, nint message, nint state)
        {
            // 只解析 INFO 和 ERROR，跳过启动时逐张量输出的调试日志。
            if (message == 0 || level is not (2 or 4)) return;
            try
            {
                if (GCHandle.FromIntPtr(state).Target is not GpuDiagnostics diagnostics ||
                    level == 2 && !diagnostics._checkPlacement ||
                    Marshal.PtrToStringUTF8(message) is not { } text) return;
                if (level == 4 && diagnostics._previousLog != 0)
                {
                    // 原生 GPU 设备丢失可能直接退出进程，保留父进程可据以重启的原生日志。
                    var write = (delegate* unmanaged[Cdecl]<int, nint, nint, void>)diagnostics._previousLog;
                    write(level, message, diagnostics._previousData);
                }
                ReadOnlySpan<char> line = text.AsSpan().TrimEnd();
                if (level == 2)
                {
                    const string visionPrefix = "mtmd_backends: using ";
                    const string visionSuffix = " backend";
                    if (line.Length > visionPrefix.Length + visionSuffix.Length &&
                        line.StartsWith(visionPrefix, StringComparison.Ordinal) && line.EndsWith(visionSuffix, StringComparison.Ordinal) &&
                        line[visionPrefix.Length..^visionSuffix.Length].Equals(diagnostics._native.DeviceName, StringComparison.Ordinal))
                        diagnostics.VisionUsedGpu = true;
                    if (line.StartsWith("load_tensors: offloaded ", StringComparison.Ordinal))
                        diagnostics.OffloadedLayers = ReadFullyOffloadedLayers(line);
                    if (!diagnostics._hasDeviceModelBuffer && HasVulkanModelBuffer(line, diagnostics._native.DeviceName))
                        diagnostics._hasDeviceModelBuffer = true;
                    return;
                }

                MangaGpuFailure? failure = ClassifyVulkanError(line, diagnostics._native.DeviceName);
                if (failure == MangaGpuFailure.DeviceLost || diagnostics.Failure is null) diagnostics.Failure = failure;
            }
            catch { /* 原生日志回调不可抛出托管异常。 */ }
        }

        public void Dispose()
        {
            if (_vision is { } vision) vision.SetLog(0, 0);
            _native.SetLog(_previousLog, _previousData);
            _handle.Free();
        }
    }

    internal static int ReadFullyOffloadedLayers(ReadOnlySpan<char> message)
    {
        const string prefix = "load_tensors: offloaded ";
        const string suffix = " layers to GPU";
        if (message.Length <= prefix.Length + suffix.Length || !message.StartsWith(prefix, StringComparison.Ordinal) ||
            !message.EndsWith(suffix, StringComparison.Ordinal)) return 0;
        ReadOnlySpan<char> counts = message[prefix.Length..^suffix.Length];
        int separator = counts.IndexOf('/');
        return separator > 0 && int.TryParse(counts[..separator], out int offloaded) &&
            int.TryParse(counts[(separator + 1)..], out int total) && offloaded == total && offloaded > 0 ? offloaded : 0;
    }

    internal static bool HasVulkanModelBuffer(ReadOnlySpan<char> message, string deviceName)
    {
        // b12650 层数来自请求的设备分配，张量模型缓冲区可确认原生运行时实际使用了该设备。
        const string prefix = "load_tensors:";
        const string marker = " model buffer size =";
        const string unit = " MiB";
        if (!message.StartsWith(prefix, StringComparison.Ordinal) || !message.EndsWith(unit, StringComparison.Ordinal))
            return false;
        int field = message.IndexOf(marker, StringComparison.Ordinal);
        return field > prefix.Length && message[prefix.Length..field].Trim().Equals(deviceName, StringComparison.Ordinal) &&
            decimal.TryParse(message[(field + marker.Length)..^unit.Length].Trim(), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal amount) && amount > 0;
    }

    internal static MangaGpuFailure? ClassifyVulkanError(ReadOnlySpan<char> message, string deviceName)
    {
        if (message.Contains("VK_ERROR_DEVICE_LOST", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("ErrorDeviceLost", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith("ggml_vulkan: device lost on ", StringComparison.Ordinal))
            return MangaGpuFailure.DeviceLost;

        if (message.Contains("VK_ERROR_OUT_OF_DEVICE_MEMORY", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("ErrorOutOfDeviceMemory", StringComparison.OrdinalIgnoreCase))
            return MangaGpuFailure.OutOfMemory;

        const string allocationPrefix = ": failed to allocate ";
        int allocation = message.IndexOf(allocationPrefix, StringComparison.Ordinal);
        if (allocation >= 0)
        {
            ReadOnlySpan<char> buffer = message[(allocation + allocationPrefix.Length)..];
            if (buffer.StartsWith(deviceName, StringComparison.Ordinal) &&
                buffer[deviceName.Length..].StartsWith(" buffer of size ", StringComparison.Ordinal))
                return MangaGpuFailure.OutOfMemory;
        }

        return message.Contains("failed to initialize \"Vulkan", StringComparison.OrdinalIgnoreCase)
            ? MangaGpuFailure.Unavailable : null;
    }
}
