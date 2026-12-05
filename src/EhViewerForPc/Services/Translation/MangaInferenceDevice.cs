using System.Diagnostics;

namespace EhViewerForPc.Services;

internal enum MangaInferenceStage { Detection, Recognition, Bubble, Translation }
internal enum MangaExecutionProvider { Cpu, DirectMl, Vulkan, Mixed }
internal enum MangaGpuFailure { Unavailable, OutOfMemory, DeviceLost, ExecutionFailed }

internal static class MangaDevicePolicy
{
    internal static MangaExecutionProvider PreferredProvider(MangaInferenceStage stage, bool isJmanga = false) => stage switch
    {
        MangaInferenceStage.Detection or MangaInferenceStage.Bubble => MangaExecutionProvider.DirectMl,
        MangaInferenceStage.Recognition => MangaExecutionProvider.Vulkan,
        MangaInferenceStage.Translation => isJmanga ? MangaExecutionProvider.DirectMl : MangaExecutionProvider.Vulkan,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };
}

internal readonly record struct MangaStageRecovery(MangaInferenceStage Stage, MangaGpuFailure Reason);

internal sealed class MangaWorkerRecoveryBudget
{
    private Dictionary<MangaInferenceStage, MangaGpuFailure>? _cpuStages;
    private bool _retriedUnknownNativeFailure;

    internal IReadOnlyDictionary<MangaInferenceStage, MangaGpuFailure>? CpuStages => _cpuStages;
    internal bool AllowConcurrentPreparation => !_retriedUnknownNativeFailure;

    internal bool TrySchedule(MangaStageRecovery? recovery)
    {
        if (recovery is { } known)
        {
            _cpuStages ??= [];
            return _cpuStages.TryAdd(known.Stage, known.Reason);
        }
        if (_retriedUnknownNativeFailure) return false;
        _retriedUnknownNativeFailure = true;
        return true;
    }

    internal static MangaGpuFailure? FailureFor(IReadOnlyDictionary<MangaInferenceStage, MangaGpuFailure>? cpuStages,
        MangaInferenceStage stage) => cpuStages is not null && cpuStages.TryGetValue(stage, out MangaGpuFailure failure) ? failure : null;
}

internal sealed class MangaGpuException(MangaGpuFailure reason, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    internal MangaGpuFailure Reason { get; } = reason;
}

internal sealed class MangaStageDeviceLostException(MangaInferenceStage stage, MangaGpuException inner)
    : Exception(inner.Message, inner)
{
    internal MangaInferenceStage Stage { get; } = stage;
}

internal sealed record MangaStageExecution(MangaInferenceStage Stage, MangaExecutionProvider Provider,
    string? GpuName, double Milliseconds, MangaGpuFailure? Fallback);

internal sealed class MangaPageExecution(Action<MangaInferenceStage, MangaExecutionProvider>? onStage = null,
    Action? onConcurrentPreparation = null)
{
    private readonly StageState[] _stages = new StageState[4];
    private (MangaInferenceStage, MangaExecutionProvider)? _active;

    private struct StageState
    {
        internal bool Used;
        internal MangaExecutionProvider Provider;
        internal string? GpuName;
        internal double Milliseconds;
        internal MangaGpuFailure? Fallback;
    }

    internal void ReportConcurrentPreparation() => onConcurrentPreparation?.Invoke();

    internal void Enter(MangaInferenceStage stage, MangaExecutionProvider provider)
    {
        if (_active == (stage, provider)) return;
        _active = (stage, provider);
        onStage?.Invoke(stage, provider);
    }

    internal void Add(MangaInferenceStage stage, MangaExecutionProvider provider, string? gpuName,
        long started, MangaGpuFailure? fallback)
    {
        ref StageState state = ref _stages[(int)stage];
        state.Provider = state.Used && state.Provider != provider ? MangaExecutionProvider.Mixed : provider;
        state.Used = true;
        if (state.GpuName is null && !string.IsNullOrWhiteSpace(gpuName))
            state.GpuName = gpuName[..Math.Min(160, gpuName.Length)];
        state.Milliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        state.Fallback = fallback;
    }

    internal MangaStageExecution[] Snapshot()
    {
        var entries = new List<MangaStageExecution>(_stages.Length);
        for (int i = 0; i < _stages.Length; i++)
        {
            StageState stage = _stages[i];
            if (stage.Used)
                entries.Add(new((MangaInferenceStage)i, stage.Provider, stage.GpuName, stage.Milliseconds, stage.Fallback));
        }
        return entries.ToArray();
    }
}

/// <summary>工作进程串行持有一个阶段的会话，自身的 GPU 异常只切换该阶段。</summary>
internal sealed class MangaInferenceSlot<T>(MangaInferenceStage stage, MangaExecutionProvider gpuProvider,
    Func<T, string?> gpuName, bool preferGpu = true, MangaGpuFailure? initialFallback = null) : IDisposable
    where T : class, IDisposable
{
    private T? _session;
    private MangaGpuFailure? _fallback = initialFallback;

    internal T? Session => _session;
    internal bool CanTryGpu => preferGpu && _fallback is null;

    internal TResult Run<TResult>(MangaPageExecution execution, Func<bool, T> open, Func<T, TResult> run,
        CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        if (CanTryGpu)
        {
            try
            {
                return RunOnDevice(true, gpuProvider);
            }
            catch (MangaGpuException ex)
            {
                // 设备丢失时让父进程先终止并等待进程退出，包括取消与丢失同时发生的情况。
                if (ex.Reason == MangaGpuFailure.DeviceLost) throw new MangaStageDeviceLostException(stage, ex);
                Reset();
                token.ThrowIfCancellationRequested();
                _fallback = ex.Reason;
            }
        }
        return RunOnDevice(false, MangaExecutionProvider.Cpu);

        TResult RunOnDevice(bool useGpu, MangaExecutionProvider provider)
        {
            token.ThrowIfCancellationRequested();
            execution.Enter(stage, provider);
            T session = _session ??= open(useGpu);
            TResult result;
            try { result = run(session); }
            catch (MangaTranslationRegionLimitException ex) when (ex.PartialTranslation is not null)
            {
                // 达到生成上限仍运行了原生推理，保留实际设备和耗时。
                token.ThrowIfCancellationRequested();
                execution.Add(stage, provider, useGpu ? gpuName(session) : null, started, _fallback);
                throw;
            }
            token.ThrowIfCancellationRequested();
            execution.Add(stage, provider, useGpu ? gpuName(session) : null, started, _fallback);
            return result;
        }
    }

    internal void Reset()
    {
        T? session = _session;
        _session = null;
        session?.Dispose();
    }

    public void Dispose() => Reset();
}
