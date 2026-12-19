using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace EhViewerForPc.Services;

internal readonly record struct PaddleOcrVlReading(string Text, bool Truncated);

internal sealed unsafe class PaddleOcrVlRecognizer : IDisposable
{
    private const uint ContextTokens = 2048;
    private const uint BatchTokens = 512;
    private const int OutputTokens = 512;
    private const int Decode = 1; // LLAMA_PROCESS_TYPE_DECODE

    // 固定权重的聊天模板。libmtmd 用模型规定的图像起止标记及位置替换媒体占位符。
    private static ReadOnlySpan<byte> Prompt => "<|begin_of_sentence|>User: <__media__>OCR:\nAssistant:\n"u8;

    private readonly object _gate = new();
    private readonly LlamaNative _native;
    private readonly LlamaNative.MultimodalApi _visionApi;
    private readonly bool _useGpu;
    private FileStream? _textFile;
    private FileStream? _visionFile;
    private nint* _devices;
    private nint _textModel;
    private nint _context;
    private nint _vision;
    private nint _vocabulary;
    private nint _memory;
    private nint _decodeBatch;
    private nint _sampler;
    private int _batchSize;
    private int _inputCapacity;
    private bool _disposed;

    internal string Provider { get; }
    internal string DeviceName { get; }
    internal string? GpuName { get; }

    internal PaddleOcrVlRecognizer(string modelDirectory, string runtimeDirectory, bool useGpu, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        MangaOcrModel model = MangaOcrModel.Current;
        string textPath = Path.Combine(modelDirectory, model.TextFile);
        string visionPath = Path.Combine(modelDirectory, model.VisionFile);
        if (!MangaTranslationBackendService.IsLocalFile(textPath, model.TextBytes) ||
            !MangaTranslationBackendService.IsLocalFile(visionPath, model.VisionBytes))
            throw new MangaTranslationException("PaddleOCR-VL 模型文件未准备完整。", requiresSetup: true);

        _native = LlamaNative.Get(runtimeDirectory);
        _visionApi = _native.Multimodal;
        nint device = useGpu ? _native.Device : 0;
        _useGpu = useGpu;
        Provider = useGpu ? "Vulkan" : "CPU";
        DeviceName = useGpu ? _native.DeviceName : "CPU";
        GpuName = useGpu ? _native.DeviceDescription : null;
        try
        {
            _textFile = OpenModel(textPath, model.TextBytes);
            _visionFile = OpenModel(visionPath, model.VisionBytes);
            Initialize(textPath, visionPath, device, token);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static FileStream OpenModel(string path, long expectedLength)
    {
        FileStream? stream = null;
        try
        {
            stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != expectedLength)
                throw new MangaTranslationException("PaddleOCR-VL 模型文件已变化，请重新检查模型。", requiresSetup: true);
            FileStream opened = stream;
            stream = null;
            return opened;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MangaTranslationException("无法读取 PaddleOCR-VL 模型文件。", requiresSetup: true);
        }
        finally { stream?.Dispose(); }
    }

    private void Initialize(string textPath, string visionPath, nint device, CancellationToken token)
    {
        _devices = (nint*)NativeMemory.AllocZeroed(2, (nuint)sizeof(nint));
        _devices[0] = device;
        bool useGpu = device != 0;
        int threads = Math.Min(Environment.ProcessorCount, useGpu ? 4 : 8);
        GCHandle loadToken = GCHandle.Alloc(token);
        try
        {
            nint progress = (nint)(delegate* unmanaged[Cdecl]<float, nint, byte>)&CheckProgress;
            nint progressData = GCHandle.ToIntPtr(loadToken);
            LlamaNative.ModelParameters textParameters = _native.DefaultModelParameters();
            textParameters.Devices = (nint)_devices;
            textParameters.GpuLayers = useGpu ? -1 : 0;
            textParameters.ProgressCallback = progress;
            textParameters.ProgressData = progressData;

            LlamaNative.VisionParameters visionParameters = _visionApi.DefaultParameters();
            visionParameters.UseGpu = useGpu ? (byte)1 : (byte)0;
            visionParameters.Device = device;
            visionParameters.Threads = threads;
            visionParameters.PrintTimings = 0;
            visionParameters.Warmup = 0;
            visionParameters.ProgressCallback = progress;
            visionParameters.ProgressData = progressData;

            byte[] textUtf8 = Encoding.UTF8.GetBytes(textPath + '\0');
            byte[] visionUtf8 = Encoding.UTF8.GetBytes(visionPath + '\0');
            lock (_native.ModelLoadGate)
            {
                token.ThrowIfCancellationRequested();
                using var diagnostics = useGpu ? new LlamaNative.GpuDiagnostics(_native, _visionApi, checkPlacement: true) : null;
                fixed (byte* path = textUtf8) _textModel = _native.ModelLoad(path, textParameters);
                token.ThrowIfCancellationRequested();
                const string textError = "无法加载 PaddleOCR-VL 文本模型。";
                if (_textModel == 0) throw diagnostics?.LoadError(textError) ?? new MangaTranslationException(textError);
                if (diagnostics is { HasDeviceModel: false })
                    throw new MangaGpuException(diagnostics.Failure ?? MangaGpuFailure.ExecutionFailed, "Vulkan 未加载 PaddleOCR-VL 文本模型的全部层。");

                fixed (byte* path = visionUtf8) _vision = _visionApi.Initialize(path, _textModel, visionParameters);
                token.ThrowIfCancellationRequested();
                const string visionError = "无法加载 PaddleOCR-VL 视觉模型。";
                if (_vision == 0) throw diagnostics?.LoadError(visionError) ?? new MangaTranslationException(visionError);
                if (_visionApi.SupportsVision(_vision) == 0)
                    throw new MangaTranslationException("无法加载 PaddleOCR-VL 视觉模型。");
                if (diagnostics is { VisionUsedGpu: false })
                    throw new MangaGpuException(diagnostics.Failure ?? MangaGpuFailure.ExecutionFailed, "PaddleOCR-VL 视觉模型未在 Vulkan 上执行。");

                LlamaNative.ContextParameters contextParameters = _native.DefaultContextParameters();
                contextParameters.ContextSize = ContextTokens;
                contextParameters.BatchSize = BatchTokens;
                contextParameters.MicroBatchSize = BatchTokens;
                contextParameters.SequenceCount = 1;
                contextParameters.Threads = threads;
                contextParameters.BatchThreads = threads;
                _context = _native.ContextCreate(_textModel, contextParameters);
                token.ThrowIfCancellationRequested();
                const string contextError = "无法创建 PaddleOCR-VL 识别上下文。";
                if (_context == 0) throw diagnostics?.LoadError(contextError) ?? new MangaTranslationException(contextError);
            }
        }
        finally { loadToken.Free(); }

        _vocabulary = _native.GetVocabulary(_textModel);
        _memory = _native.GetMemory(_context);
        _batchSize = (int)Math.Min(_native.GetBatchSize(_context), BatchTokens);
        _inputCapacity = (int)Math.Min(_native.GetContextSize(_context), ContextTokens) - OutputTokens;
        _decodeBatch = _visionApi.CreateBatch(_context);
        _sampler = _visionApi.CreateGreedySampler();
        if (_vocabulary == 0 || _memory == 0 || _decodeBatch == 0 || _sampler == 0 || _batchSize < 1 || _inputCapacity < 1)
            throw new MangaTranslationException("PaddleOCR-VL 识别上下文不可用。");
    }

    internal PaddleOcrVlReading Recognize(ReadOnlySpan<byte> rgb, int width, int height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || rgb.Length % 3 != 0 || (long)width * height != rgb.Length / 3)
            throw new ArgumentException("识别输入必须为非空的紧密 RGB 图像。", nameof(rgb));

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            if (!_useGpu) return RecognizeRegion(rgb, width, height, token);

            lock (_native.ModelLoadGate)
            {
                using var diagnostics = new LlamaNative.GpuDiagnostics(_native, _visionApi);
                try { return RecognizeRegion(rgb, width, height, token); }
                catch (MangaTranslationException ex) when (diagnostics.Failure.HasValue)
                {
                    token.ThrowIfCancellationRequested();
                    throw new MangaGpuException(diagnostics.Failure.Value, ex.Message, ex);
                }
            }
        }
    }

    private PaddleOcrVlReading RecognizeRegion(ReadOnlySpan<byte> rgb, int width, int height, CancellationToken token)
    {
        try
        {
            int? position = EvaluatePrompt(rgb, width, height, token);
            return position.HasValue ? Generate(position.Value, token) : new("", Truncated: true);
        }
        finally
        {
            // Vulkan 不支持中断在途调用。同步原生队列后清空 KV，下一块不继承旧输入。
            _native.Synchronize(_context);
            _native.ClearMemory(_memory, 0);
        }
    }

    private int? EvaluatePrompt(ReadOnlySpan<byte> rgb, int width, int height, CancellationToken token)
    {
        nint bitmap;
        fixed (byte* data = rgb) bitmap = _visionApi.CreateBitmap((uint)width, (uint)height, data);
        if (bitmap == 0) throw new MangaTranslationException("无法载入当前识别图像。");
        nint chunks = 0;
        try
        {
            chunks = _visionApi.CreateChunks();
            fixed (byte* prompt = Prompt)
            {
                var input = new LlamaNative.VisionInput
                {
                    Text = prompt,
                    TextLength = (nuint)Prompt.Length,
                    ParseSpecial = 1,
                };
                if (chunks == 0 || _visionApi.Tokenize(_vision, chunks, &input, &bitmap, 1) != 0)
                    throw new MangaTranslationException("无法准备 PaddleOCR-VL 识别输入。");
            }
            token.ThrowIfCancellationRequested();
            nuint count = _visionApi.CountChunks(chunks);
            if (count == 0) throw new MangaTranslationException("PaddleOCR-VL 未生成识别输入。");
            if (_visionApi.CountTokens(chunks) > (nuint)_inputCapacity) return null;

            int position = 0;
            for (nuint index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                nint chunk = _visionApi.GetChunk(chunks, index);
                byte logitsLast = index + 1 == count ? (byte)1 : (byte)0;
                int result = _visionApi.EvaluateChunk(_vision, _context, chunk, position, 0, _batchSize, logitsLast, &position);
                CheckInferenceResult(result, "PaddleOCR-VL 图文推理失败。", token);
            }
            token.ThrowIfCancellationRequested();
            return position;
        }
        finally
        {
            _native.Synchronize(_context);
            if (chunks != 0) _visionApi.FreeChunks(chunks);
            _visionApi.FreeBitmap(bitmap);
        }
    }

    private PaddleOcrVlReading Generate(int position, CancellationToken token)
    {
        // 漫画微调版按单框训练，采用其建议的最大生成长度；官方版继续支持长段落。
        int limit = MangaOcrModel.Current == MangaOcrModel.Manga ? 128 : OutputTokens;
        Span<int> output = stackalloc int[limit];
        for (int count = 0; count < output.Length; count++)
        {
            int next = Sample(token);
            if (_native.IsEndOfGeneration(_vocabulary, next) != 0)
                return new(DecodeText(output[..count]), Truncated: false);

            output[count] = next;
            if (HasRepetitionLoop(output[..(count + 1)]))
                return new(DecodeText(output[..(count + 1)]), Truncated: true);
            _visionApi.ClearBatch(_decodeBatch);
            int index = _visionApi.AddToken(_decodeBatch, 0, next);
            if (index < 0 || _visionApi.SetPosition(_decodeBatch, index, &position) == 0 ||
                _visionApi.SetOutputLogits(_decodeBatch, index, 1) == 0)
                throw new MangaTranslationException("PaddleOCR-VL 文字生成失败。");
            CheckInferenceResult(_visionApi.Process(_context, Decode, _decodeBatch), "PaddleOCR-VL 文字生成失败。", token);
            position++;
        }

        bool truncated = _native.IsEndOfGeneration(_vocabulary, Sample(token)) == 0;
        return new(DecodeText(output), truncated);
    }

    // 小字、空白裁块偶尔让贪心解码循环。只在连续 64 个词元严格周期重复时中止，
    // 保留已识别的原文并标为待复核，不要把正常的短拟声词、叫喊或省略号当成故障。
    internal static bool HasRepetitionLoop(ReadOnlySpan<int> tokens)
    {
        const int window = 64;
        if (tokens.Length < window) return false;
        ReadOnlySpan<int> tail = tokens[^window..];
        for (int period = 1; period <= 8; period++)
            if (tail[^1] == tail[^(period + 1)] && tail[period..].SequenceEqual(tail[..^period]))
                return true;
        return false;
    }

    private static void CheckInferenceResult(int result, string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (result != 0) throw new MangaTranslationException(message);
    }

    private int Sample(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int sample = _native.SamplerSample(_sampler, _context, -1);
        token.ThrowIfCancellationRequested();
        return sample >= 0 ? sample : throw new MangaTranslationException("PaddleOCR-VL 文字采样失败。");
    }

    private string DecodeText(ReadOnlySpan<int> tokens)
    {
        if (tokens.IsEmpty) return "";
        fixed (int* ids = tokens)
        {
            int capacity = -_native.Detokenize(_vocabulary, ids, tokens.Length, null, 0, 1, 0);
            if (capacity == 0) return "";
            if (capacity < 0) throw new MangaTranslationException("无法解码 PaddleOCR-VL 识别结果。");
            byte[] bytes = ArrayPool<byte>.Shared.Rent(capacity);
            try
            {
                fixed (byte* output = bytes)
                {
                    int length = _native.Detokenize(_vocabulary, ids, tokens.Length, output, capacity, 1, 0);
                    if (length < 0 || length > capacity) throw new MangaTranslationException("无法解码 PaddleOCR-VL 识别结果。");
                    return Encoding.UTF8.GetString(bytes.AsSpan(0, length)).Trim();
                }
            }
            finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte CheckProgress(float _, nint data)
    {
        try
        {
            return GCHandle.FromIntPtr(data).Target is CancellationToken token && !token.IsCancellationRequested
                ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_context != 0) _native.Synchronize(_context);
            if (_sampler != 0) _native.SamplerFree(_sampler);
            if (_decodeBatch != 0) _visionApi.FreeBatch(_decodeBatch);
            if (_context != 0) _native.ContextFree(_context);
            if (_vision != 0) _visionApi.Free(_vision);
            if (_textModel != 0) _native.ModelFree(_textModel);
            NativeMemory.Free(_devices);
            try { _visionFile?.Dispose(); }
            finally { _textFile?.Dispose(); }
        }
    }
}
