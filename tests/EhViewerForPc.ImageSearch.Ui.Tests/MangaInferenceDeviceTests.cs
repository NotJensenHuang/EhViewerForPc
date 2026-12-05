using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaInferenceDeviceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothTranslationModelsPreferGpuAtEveryInferenceStage(bool isJmanga)
    {
        Assert.Equal(MangaExecutionProvider.DirectMl, MangaDevicePolicy.PreferredProvider(MangaInferenceStage.Detection, isJmanga));
        Assert.Equal(MangaExecutionProvider.Vulkan, MangaDevicePolicy.PreferredProvider(MangaInferenceStage.Recognition, isJmanga));
        Assert.Equal(MangaExecutionProvider.DirectMl, MangaDevicePolicy.PreferredProvider(MangaInferenceStage.Bubble, isJmanga));
        Assert.Equal(isJmanga ? MangaExecutionProvider.DirectMl : MangaExecutionProvider.Vulkan,
            MangaDevicePolicy.PreferredProvider(MangaInferenceStage.Translation, isJmanga));
    }

    [Fact]
    public void OnlyTheFailingStageSwitchesAndReportsMixedResultsForThePage()
    {
        var order = new List<string>();
        using var detector = Slot(MangaInferenceStage.Detection);
        using var recognition = Slot(MangaInferenceStage.Recognition);
        var execution = new MangaPageExecution();
        CancellationToken token = TestContext.Current.CancellationToken;

        FakeSession Open(bool gpu)
        {
            order.Add(gpu ? "GPU" : "CPU");
            return new FakeSession(gpu, () => order.Add(gpu ? "释放 GPU" : "释放 CPU"));
        }

        Assert.True(detector.Run(execution, Open, session => session.Gpu, token));
        Assert.True(recognition.Run(execution, Open, session => session.Gpu, token));
        Assert.False(recognition.Run(execution, Open, session =>
        {
            if (session.Gpu) throw new MangaGpuException(MangaGpuFailure.OutOfMemory, "fixture");
            return session.Gpu;
        }, token));
        Assert.Equal(["GPU", "GPU", "释放 GPU", "CPU"], order);
        Assert.Collection(execution.Snapshot(),
            detection =>
            {
                Assert.Equal(MangaExecutionProvider.DirectMl, detection.Provider);
                Assert.Null(detection.Fallback);
            },
            mixed =>
            {
                Assert.Equal(MangaExecutionProvider.Mixed, mixed.Provider);
                Assert.Equal("测试 GPU", mixed.GpuName);
                Assert.Equal(MangaGpuFailure.OutOfMemory, mixed.Fallback);
            });

        var next = new MangaPageExecution();
        Assert.False(recognition.Run(next, Open, session => session.Gpu, token));
        Assert.True(detector.Run(next, Open, session => session.Gpu, token));
        Assert.Equal(MangaExecutionProvider.Cpu,
            Assert.Single(next.Snapshot(), stage => stage.Stage == MangaInferenceStage.Recognition).Provider);

        using var newWorkerRecognition = Slot(MangaInferenceStage.Recognition);
        Assert.True(newWorkerRecognition.Run(new MangaPageExecution(), Open, session => session.Gpu, token));
    }

    [Fact]
    public void BadModelCannotTriggerCpuAndCancellationWinsOverGpuFailure()
    {
        using var stage = Slot(MangaInferenceStage.Recognition);
        var devices = new List<bool>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        FakeSession BadModel(bool gpu)
        {
            devices.Add(gpu);
            throw new MangaTranslationException("模型格式错误", requiresSetup: true);
        }

        Assert.Throws<MangaTranslationException>(() => stage.Run(new MangaPageExecution(), BadModel, _ => true, cancel.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => stage.Run(new MangaPageExecution(), gpu =>
        {
            devices.Add(gpu);
            cancel.Cancel();
            throw new MangaGpuException(MangaGpuFailure.Unavailable, "fixture");
        }, _ => true, cancel.Token));
        Assert.Equal([true, true], devices);
    }

    [Fact]
    public void DeviceLossRequiresAReplacementProcessAndOnlyThatStageStartsOnCpu()
    {
        using var gpu = Slot(MangaInferenceStage.Bubble);
        var devices = new List<bool>();
        CancellationToken token = TestContext.Current.CancellationToken;
        FakeSession Open(bool useGpu)
        {
            devices.Add(useGpu);
            return new(useGpu);
        }

        var lost = Assert.Throws<MangaStageDeviceLostException>(() => gpu.Run<bool>(new MangaPageExecution(), Open,
            _ => throw new MangaGpuException(MangaGpuFailure.DeviceLost, "fixture"), token));
        Assert.Equal(MangaInferenceStage.Bubble, lost.Stage);
        Assert.Equal([true], devices);

        var execution = new MangaPageExecution();
        using var recovered = new MangaInferenceSlot<FakeSession>(lost.Stage, MangaExecutionProvider.DirectMl,
            _ => "测试 GPU", initialFallback: MangaGpuFailure.DeviceLost);
        Assert.False(recovered.Run(execution, Open, session => session.Gpu, token));
        Assert.Equal(MangaGpuFailure.DeviceLost, Assert.Single(execution.Snapshot()).Fallback);
        Assert.Equal([true, false], devices);
    }

    [Fact]
    public void RecoveryBudgetAccumulatesExplicitStagesAndRejectsRepeatFailure()
    {
        var budget = new MangaWorkerRecoveryBudget();
        var recognition = new MangaStageRecovery(MangaInferenceStage.Recognition, MangaGpuFailure.DeviceLost);
        var translation = new MangaStageRecovery(MangaInferenceStage.Translation, MangaGpuFailure.ExecutionFailed);

        Assert.True(budget.TrySchedule(recognition));
        Assert.True(budget.TrySchedule(translation));
        Assert.True(budget.AllowConcurrentPreparation);
        Assert.False(budget.TrySchedule(recognition));
        Assert.False(budget.TrySchedule(translation));
        Assert.True(budget.TrySchedule(null));
        Assert.False(budget.AllowConcurrentPreparation);
        Assert.False(budget.TrySchedule(null));

        Assert.Equal(MangaGpuFailure.DeviceLost, MangaWorkerRecoveryBudget.FailureFor(budget.CpuStages, MangaInferenceStage.Recognition));
        Assert.Equal(MangaGpuFailure.ExecutionFailed, MangaWorkerRecoveryBudget.FailureFor(budget.CpuStages, MangaInferenceStage.Translation));
        Assert.Null(MangaWorkerRecoveryBudget.FailureFor(budget.CpuStages, MangaInferenceStage.Detection));
    }

    [Fact]
    public void GpuFailureDuringCancellationDisposesTheFaultedSession()
    {
        using var slot = Slot(MangaInferenceStage.Recognition);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bool disposed = false;

        Assert.ThrowsAny<OperationCanceledException>(() => slot.Run<bool>(new MangaPageExecution(),
            gpu => new(gpu, () => disposed = true), _ =>
            {
                cancellation.Cancel();
                throw new MangaGpuException(MangaGpuFailure.ExecutionFailed, "fixture");
            }, cancellation.Token));
        Assert.True(disposed);
        Assert.Null(slot.Session);
    }

    [Fact]
    public void GenerationLimitWithPartialOutputKeepsExecutionTelemetry()
    {
        using var slot = Slot(MangaInferenceStage.Translation);
        var execution = new MangaPageExecution();
        Assert.Throws<MangaTranslationRegionLimitException>(() => slot.Run<bool>(execution, gpu => new(gpu), _ =>
            throw new MangaTranslationRegionLimitException("部分译文"), TestContext.Current.CancellationToken));
        var stage = Assert.Single(execution.Snapshot());
        Assert.Equal(MangaExecutionProvider.Vulkan, stage.Provider);
        Assert.Null(stage.Fallback);
    }

    private static MangaInferenceSlot<FakeSession> Slot(MangaInferenceStage stage) =>
        new(stage, MangaDevicePolicy.PreferredProvider(stage), _ => "测试 GPU");

    private sealed class FakeSession(bool gpu, Action? onDispose = null) : IDisposable
    {
        internal bool Gpu => gpu;
        public void Dispose() => onDispose?.Invoke();
    }
}
