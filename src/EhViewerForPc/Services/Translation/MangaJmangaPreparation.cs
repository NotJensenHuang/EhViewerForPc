namespace EhViewerForPc.Services;

/// <summary>持有当前页准备中的 JManga，会话只移交给串行推理阶段。</summary>
internal sealed class MangaJmangaPreparation(string runtimeDirectory, string modelDirectory) : IDisposable
{
    private (Task<JMangaTranslator> Load, CancellationTokenSource Cancellation)? _pending;
    private Task _releasing = Task.CompletedTask;

    internal bool IsReleasing => !_releasing.IsCompleted;

    internal void Start(CancellationToken token, Action starting)
    {
        if (_pending is not null || IsReleasing) return;
        token.ThrowIfCancellationRequested();
        // 在原生任务开始前先通知父进程，令并行窗口中的崩溃保持未知归因。
        starting();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _pending = (Task.Run(() => JMangaTranslator.Load(runtimeDirectory, modelDirectory, useGpu: true, cancellation.Token)),
            cancellation);
    }

    internal JMangaTranslator Load(bool useGpu, CancellationToken token)
    {
        if (!useGpu || _pending is not { } preparation)
        {
            // 下一页可以先检测，但不能一边释放取消的建图，一边再加载同一模型。
            _releasing.WaitAsync(token).GetAwaiter().GetResult();
            return JMangaTranslator.Load(runtimeDirectory, modelDirectory, useGpu, token);
        }

        _pending = null;
        try { return preparation.Load.GetAwaiter().GetResult(); }
        finally { preparation.Cancellation.Dispose(); }
    }

    internal void AbandonUnused()
    {
        if (_pending is not { } preparation) return;
        _pending = null;
        preparation.Cancellation.Cancel();
        _releasing = ReleaseUnusedAsync(preparation.Load, preparation.Cancellation);
    }

    private static async Task ReleaseUnusedAsync(Task<JMangaTranslator> loading, CancellationTokenSource cancellation)
    {
        try
        {
            using JMangaTranslator unused = await loading.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        // 没有使用该译者的页无需等待准备或受其错误影响；实际使用时由 Load 传播故障。
        catch (Exception) { }
        finally { cancellation.Dispose(); }
    }

    public void Dispose()
    {
        AbandonUnused();
        _releasing.GetAwaiter().GetResult();
    }
}
