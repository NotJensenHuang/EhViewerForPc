using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace EhViewerForPc.Services;

internal sealed class MangaWorkerRecoveryException(MangaStageRecovery? recoverOnCpu)
    : Exception("本地漫画翻译后端的推理进程已中止。")
{
    internal MangaStageRecovery? RecoverOnCpu { get; } = recoverOnCpu;
}

internal readonly record struct MangaRestoredPageContext(string Summary, CancellationToken Token);

/// <summary>通过匿名标准输入输出管道管理一个顺序处理页图的工作进程。</summary>
internal sealed class MangaTranslationConnection : IAsyncDisposable
{
    private static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(2);
    private readonly MangaTranslationBackendPaths _resources;
    private readonly Process _process;
    private readonly Task _stderr;
    private readonly byte[] _buffer = new byte[4096];
    private int _bufferStart;
    private int _bufferEnd;
    private volatile int _vulkanFailure = -1;
    private (MangaInferenceStage Stage, MangaExecutionProvider Provider)? _activeStage;
    private bool _concurrentPreparation;
    private bool _usable = true;
    private MangaTranslationPageContext _lastDeliveredPage;
    private CancellationToken _lastDeliveredToken;
    private string? _lastDeliveredSummary;
    private MangaTranslationPageContext _precedingDeliveredPage;
    private CancellationToken _precedingDeliveredToken;
    private string? _precedingDeliveredSummary;

    internal MangaTranslationConnection(ProcessStartInfo start, MangaTranslationBackendPaths resources)
    {
        _resources = resources;
        try { _process = Process.Start(start) ?? throw MangaTranslationService.WorkerError(-1); }
        catch (Win32Exception) { throw MangaTranslationService.WorkerError(-1); }
        _stderr = ObserveNativeErrorsAsync();
    }

    internal bool IsUsable => _usable && !_process.HasExited;

    internal bool Matches(MangaTranslationBackendPaths resources) => IsUsable && _resources == resources;

    internal async Task<MangaTranslationResponse> TranslateAsync(string snapshot, int width, int height, CancellationToken token,
        MangaTranslationPageContext context = default, MangaRestoredPageContext? restored = null)
    {
        token.ThrowIfCancellationRequested();
        _activeStage = null;
        _concurrentPreparation = false;
        _vulkanFailure = -1;
        if (restored?.Token.IsCancellationRequested == true) restored = null;
        try
        {
            bool usePrior = restored is not null || CanUsePriorPage(context);
            string request = context.Reader == Guid.Empty ? snapshot :
                FormattableString.Invariant($"{snapshot}\t{context.Reader:N}\t{context.Page}\t{MangaTranslationWorker.PageMode(context, usePrior)}");
            if (context.Reader != Guid.Empty && (!string.IsNullOrEmpty(context.Scene) || restored is not null))
                request += "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(context.Scene ?? ""));
            if (restored is { } saved)
                request += "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(saved.Summary));
            await _process.StandardInput.WriteLineAsync(request.AsMemory(), token).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Windows 管道写入取消时可能已经写入部分帧，丢弃连接。
            _usable = false;
            throw;
        }
        catch (IOException)
        {
            _usable = false;
            throw MangaTranslationService.WorkerError(-1);
        }

        Task<string> read = ReadResponseFrameAsync();
        string frame;
        try
        {
            frame = await read.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await CancelPageAsync(read).ConfigureAwait(false);
            throw;
        }
        catch (IOException)
        {
            _usable = false;
            throw await WorkerExitAsync(token).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            _usable = false;
            throw MangaTranslationService.InvalidResponse();
        }

        if (frame.StartsWith("0 ", StringComparison.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            MangaTranslationResponse response = MangaTranslationService.ParseResponse(frame[2..], width, height);
            token.ThrowIfCancellationRequested();
            if (restored is { } saved)
            {
                _precedingDeliveredPage = new(context.Reader, context.Page - 1);
                _precedingDeliveredToken = saved.Token;
                _precedingDeliveredSummary = saved.Summary;
            }
            else if (_lastDeliveredPage.Reader != context.Reader || _lastDeliveredPage.Page != context.Page)
            {
                _precedingDeliveredPage = _lastDeliveredPage;
                _precedingDeliveredToken = _lastDeliveredToken;
                _precedingDeliveredSummary = _lastDeliveredSummary;
            }
            // 连续性只需页身份。手填语境不传到别页，也不随连接长期保留。
            _lastDeliveredPage = context with { Scene = null };
            _lastDeliveredToken = token;
            _lastDeliveredSummary = context.Reader == Guid.Empty || _resources.Model.IsJmanga
                ? null : MangaTranslationWorker.BuildPageSummary(response, _resources.Model.SupportsSceneContext);
            return response with { Recognition = _resources.Recognition };
        }
        if (frame.StartsWith("d ", StringComparison.Ordinal))
        {
            _usable = false;
            if (MangaTranslationWorker.TryParseStage(frame.AsSpan(2), out var lostStage) &&
                _activeStage is { } active && active.Stage == lostStage && active.Provider != MangaExecutionProvider.Cpu)
                throw new MangaWorkerRecoveryException(new(lostStage, MangaGpuFailure.DeviceLost));
            throw MangaTranslationService.InvalidResponse();
        }
        if (int.TryParse(frame, NumberStyles.None, CultureInfo.InvariantCulture, out int error))
            throw MangaTranslationService.WorkerError(error);

        // 资源校验失败可能在工作进程开始读取管道之前结束。
        if (frame.Length == 0) throw await WorkerExitAsync(token).ConfigureAwait(false);
        throw MangaTranslationService.InvalidResponse();
    }

    internal MangaRestoredPageContext? CapturePriorPage(MangaTranslationPageContext context)
    {
        if (!CanUsePriorPage(context)) return null;
        if (_lastDeliveredPage.Page == context.Page - 1)
            return _lastDeliveredSummary is { Length: > 0 } last ? new(last, _lastDeliveredToken) : null;
        return _precedingDeliveredSummary is { Length: > 0 } preceding ? new(preceding, _precedingDeliveredToken) : null;
    }

    private bool CanUsePriorPage(MangaTranslationPageContext context)
    {
        if (context.Reader == Guid.Empty || context.Page <= 1 || context.Reader != _lastDeliveredPage.Reader) return false;
        if (_lastDeliveredPage.Page == context.Page - 1) return !_lastDeliveredToken.IsCancellationRequested;
        return _lastDeliveredPage.Page == context.Page && _precedingDeliveredPage.Reader == context.Reader &&
            _precedingDeliveredPage.Page == context.Page - 1 && !_precedingDeliveredToken.IsCancellationRequested;
    }

    private async Task CancelPageAsync(Task<string> read)
    {
        using var timeout = new CancellationTokenSource(CancellationGrace);
        try
        {
            // 空行仅取消当前请求。读完响应后才允许提交下一页或移除正在读取的快照。
            await _process.StandardInput.WriteLineAsync(ReadOnlyMemory<char>.Empty, timeout.Token).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            string frame = await read.WaitAsync(timeout.Token).ConfigureAwait(false);
            _usable = frame == "7" || frame.StartsWith("0 ", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or MangaTranslationException or DecoderFallbackException)
        {
            _usable = false;
        }

        if (_usable) return;

        try
        {
            Kill();
            await _process.WaitForExitAsync().ConfigureAwait(false);
        }
        finally
        {
            try { await read.ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or MangaTranslationException or DecoderFallbackException) { }
        }
    }

    private async Task<Exception> WorkerExitAsync(CancellationToken token)
    {
        _usable = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ShutdownGrace);
        try
        {
            await _process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            await _stderr.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return MangaTranslationService.WorkerError(-1);
        }
        token.ThrowIfCancellationRequested();
        int status = _process.ExitCode;
        // 同时有 DirectML 准备和 OCR 时，原生退出无法可靠归因。串行重试保留原设备。
        if (status != 0 && _concurrentPreparation)
            return new MangaWorkerRecoveryException(recoverOnCpu: null);
        if (_activeStage is { } active && active.Provider != MangaExecutionProvider.Cpu)
        {
            bool directMlLost = active.Provider == MangaExecutionProvider.DirectMl &&
                unchecked((uint)status) is 0x887a0005 or 0x887a0006 or 0x887a0007; // DXGI 设备移除、挂起或重置
            if (status != 0 && directMlLost)
                return new MangaWorkerRecoveryException(new(active.Stage, MangaGpuFailure.DeviceLost));
            if (status != 0 && active.Provider == MangaExecutionProvider.Vulkan && _vulkanFailure >= 0)
                return new MangaWorkerRecoveryException(new(active.Stage, (MangaGpuFailure)_vulkanFailure));
            // 原生访问异常等只能定位到发生阶段，按原设备策略重建一次。
            if (unchecked((uint)status) is 0xc0000005 or 0xc000001d or 0xc0000374 or 0xc0000409)
                return new MangaWorkerRecoveryException(recoverOnCpu: null);
        }
        return MangaTranslationService.WorkerError(status);
    }

    private async Task ObserveNativeErrorsAsync()
    {
        Stream source = _process.StandardError.BaseStream;
        byte[] buffer = new byte[4096];
        byte[] prefix = new byte[64];
        int prefixLength = 0;
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                // 只识别原生日志的固定前缀，覆盖驱动中断前无法转换成托管异常的路径。
                for (int index = 0; index < count; index++)
                {
                    byte ch = buffer[index];
                    if (ch == (byte)'\n')
                    {
                        ObserveVulkanFailure(prefix.AsSpan(0, prefixLength));
                        prefixLength = 0;
                    }
                    else if (prefixLength < prefix.Length)
                    {
                        prefix[prefixLength++] = ch;
                    }
                }
            }
            ObserveVulkanFailure(prefix.AsSpan(0, prefixLength));
        }
        catch (IOException) { }
    }

    private void ObserveVulkanFailure(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith("ggml_vulkan: device lost on "u8))
            _vulkanFailure = (int)MangaGpuFailure.DeviceLost;
        else if (_vulkanFailure < 0 && (prefix.StartsWith("ggml_vulkan: shader module creation failed for "u8) ||
            prefix.StartsWith("ggml_vulkan: pipeline layout creation failed for "u8) ||
            prefix.StartsWith("ggml_vulkan: compute pipeline creation failed for "u8)))
            _vulkanFailure = (int)MangaGpuFailure.ExecutionFailed;
    }

    private async Task<string> ReadResponseFrameAsync()
    {
        bool preparationReported = false;
        for (int count = 0; ;)
        {
            string frame = await ReadFrameAsync().ConfigureAwait(false);
            if (!frame.StartsWith("p ", StringComparison.Ordinal))
            {
                if (_bufferStart != _bufferEnd) throw MangaTranslationService.InvalidResponse();
                return frame;
            }

            if (frame == "p jmanga" && _resources.Model.IsJmanga && !preparationReported &&
                _activeStage?.Stage != MangaInferenceStage.Translation)
            {
                preparationReported = true;
                _concurrentPreparation = true;
                continue;
            }

            if (++count > 8 || frame.Length != 5 || frame[3] != ' ' ||
                !MangaTranslationWorker.TryParseStage(frame.AsSpan(2, 1), out MangaInferenceStage stage) ||
                frame[4] is < '0' or > '2')
                throw MangaTranslationService.InvalidResponse();
            _activeStage = (stage, (MangaExecutionProvider)(frame[4] - '0'));
            if (stage == MangaInferenceStage.Translation) _concurrentPreparation = false;
        }
    }

    private async Task<string> ReadFrameAsync()
    {
        Stream pipe = _process.StandardOutput.BaseStream;
        using var result = new MemoryStream();
        while (true)
        {
            if (_bufferStart == _bufferEnd)
            {
                _bufferStart = 0;
                _bufferEnd = await pipe.ReadAsync(_buffer.AsMemory()).ConfigureAwait(false);
                if (_bufferEnd == 0) break;
            }

            int newline = Array.IndexOf(_buffer, (byte)'\n', _bufferStart, _bufferEnd - _bufferStart);
            int length = (newline < 0 ? _bufferEnd : newline) - _bufferStart;
            if (length > MangaTranslationService.MaxResponseBytes + 3 - result.Length)
                throw new MangaTranslationException("本页翻译结果超出大小限制。");
            result.Write(_buffer, _bufferStart, length);
            _bufferStart += length;
            if (newline < 0) continue;

            _bufferStart++;
            ReadOnlySpan<byte> frame = result.GetBuffer().AsSpan(0, (int)result.Length);
            if (!frame.IsEmpty && frame[^1] == (byte)'\r') frame = frame[..^1];
            if (frame.Length > MangaTranslationService.MaxResponseBytes + 2)
                throw new MangaTranslationException("本页翻译结果超出大小限制。");
            return MangaTranslationWorker.PipeEncoding.GetString(frame);
        }

        if (result.Length != 0) throw MangaTranslationService.InvalidResponse();
        return "";
    }

    private void Kill()
    {
        if (_process.HasExited) return;
        try { _process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (_process.HasExited) { }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_usable && !_process.HasExited)
            {
                try { _process.StandardInput.Close(); }
                catch (IOException) { _usable = false; }
                if (_usable)
                {
                    using var timeout = new CancellationTokenSource(ShutdownGrace);
                    try { await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested) { _usable = false; }
                }
            }

            Kill();
            await _process.WaitForExitAsync().ConfigureAwait(false);
            await _stderr.ConfigureAwait(false);
        }
        finally { _process.Dispose(); }
    }
}
