using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace EhViewerForPc.Services;

// 连续页复用模型及上下文，每个对白独立重置提示与 KV 状态。
internal sealed unsafe class LocalGgufTranslator : IDisposable
{
    private const int ContextTokens = 2048;
    private const int BatchTokens = 128;
    private const int OutputTokens = 256;
    private const int OutputBytes = 16 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly LlamaNative _native;
    private readonly bool _useGpu;
    private nint _model;
    private nint _context;
    private nint _vocabulary;
    private nint _memory;
    private nint* _devices;
    private FileStream? _modelFile;
    private GCHandle _loadStateHandle;
    private int[] _prefix = [];
    private int[] _suffix = [];
    private bool _mangaModel;
    private bool _contextModel;
    private int _turnStart = -1;
    private int _batchSize;
    private int _promptCapacity;
    private bool _disposed;

    private LocalGgufTranslator(LlamaNative native, bool useGpu)
    {
        _native = native;
        _useGpu = useGpu;
    }

    internal string Device => _useGpu ? _native.DeviceName : "CPU";
    internal string? GpuName => _useGpu ? _native.DeviceDescription : null;
    internal int OffloadedLayers { get; private set; }

    internal static LocalGgufTranslator Load(string runtimeDirectory, string modelDirectory, MangaTranslationModelOption model,
        CancellationToken token) => Load(runtimeDirectory, modelDirectory, model, useGpu: true, token);

    internal static LocalGgufTranslator Load(string runtimeDirectory, string modelDirectory, MangaTranslationModelOption model,
        bool useGpu, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string modelPath = Path.Combine(modelDirectory, model.FileName);
        if (!MangaTranslationBackendService.IsLocalFile(modelPath, model.Bytes))
            throw new MangaTranslationException("本地翻译模型未准备完整。", requiresSetup: true);

        var translator = new LocalGgufTranslator(LlamaNative.Get(runtimeDirectory), useGpu);
        try
        {
            translator.LoadModel(modelPath, model, token);
            return translator;
        }
        catch
        {
            translator.Dispose();
            throw;
        }
    }

    private void LoadModel(string modelPath, MangaTranslationModelOption model, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { _modelFile = File.Open(modelPath, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MangaTranslationException("无法读取本地翻译模型，请检查模型目录。", requiresSetup: true);
        }
        if (_modelFile.Length != model.Bytes)
            throw new MangaTranslationException("本地翻译模型文件已变化，请重新检查模型。", requiresSetup: true);

        var state = new ModelLoadState(token);
        _loadStateHandle = GCHandle.Alloc(state);
        _devices = (nint*)NativeMemory.AllocZeroed(2, (nuint)sizeof(nint));
        _devices[0] = _useGpu ? _native.Device : 0;
        LlamaNative.ModelParameters modelParameters = _native.DefaultModelParameters();
        modelParameters.Devices = (nint)_devices;
        modelParameters.GpuLayers = _useGpu ? -1 : 0;
        modelParameters.ProgressCallback = (nint)(delegate* unmanaged[Cdecl]<float, nint, byte>)&CheckModelProgress;
        modelParameters.ProgressData = GCHandle.ToIntPtr(_loadStateHandle);
        byte[] path = Encoding.UTF8.GetBytes(modelPath + '\0');
        lock (_native.ModelLoadGate)
        {
            token.ThrowIfCancellationRequested();
            using var diagnostics = _useGpu ? new LlamaNative.GpuDiagnostics(_native, checkPlacement: true) : null;
            fixed (byte* nativePath = path) _model = _native.ModelLoad(nativePath, modelParameters);
            token.ThrowIfCancellationRequested();
            const string message = "无法加载本地翻译模型。";
            if (_model == 0) throw diagnostics?.LoadError(message) ?? new MangaTranslationException(message);
            if (diagnostics is { } gpuLoad)
            {
                if (!gpuLoad.HasDeviceModel)
                    throw new MangaGpuException(gpuLoad.Failure ?? MangaGpuFailure.ExecutionFailed, "Vulkan 未加载本地翻译模型的全部层。");
                OffloadedLayers = gpuLoad.OffloadedLayers;
            }
        }

        _vocabulary = _native.GetVocabulary(_model);
        if (_vocabulary == 0)
            throw new MangaTranslationException("本地翻译模型的词表不可用。", requiresSetup: true);
        _contextModel = model.SupportsSceneContext;
        _mangaModel = model.Id switch
        {
            MangaTranslationModelOption.HyMangaId => true,
            MangaTranslationModelOption.QwenContextId or "qwen2.5-7b-ja2zh" or "qwen3-4b-ja2zh-eval" or "qwen3-8b-ja2zh-eval" => false,
            _ => throw new MangaTranslationException("未知的本地翻译模型。", requiresSetup: true),
        };
        if (_mangaModel)
        {
            int bos = ReadSpecialToken("<｜hy_begin▁of▁sentence｜>"u8);
            if (bos != _native.GetBos(_vocabulary))
                throw new MangaTranslationException("漫画翻译模型的起始标记不兼容。", requiresSetup: true);
            _prefix = [bos, ReadSpecialToken("<｜hy_User｜>"u8)];
            _suffix = [ReadSpecialToken("<｜hy_Assistant｜>"u8)];
        }
        else
        {
            int start = _turnStart = ReadSpecialToken("<|im_start|>"u8);
            int end = ReadSpecialToken("<|im_end|>"u8);
            int[] newline = TokenizeLiteral("\n");
            string instruction = _contextModel
                ? "你是漫画对白日译简中译者。只翻译当前日语对白。参考事实决定省略的动作和多义词的实际含义：动作明确时，译文说清是什么动作。不要凭写法或体裁猜测；没有足够证据确定词义时，只输出【待复核】。保持人称、语气和重复，不把参考段落翻译进去。只输出简体中文译文或【待复核】，不解释。"
                : "将以下日语字幕翻译成中文，文本可能存在识别错误，请根据语境修正后翻译。只输出中文。";
            _prefix = [start, .. TokenizeLiteral("system\n" + instruction), end, .. newline, start, .. TokenizeLiteral("user\n")];
            _suffix = _contextModel
                ? [end, .. newline, start, .. TokenizeLiteral("assistant\n"), ReadSpecialToken("<think>"u8),
                    .. TokenizeLiteral("\n\n"), ReadSpecialToken("</think>"u8), .. TokenizeLiteral("\n\n")]
                : [end, .. newline, start, .. TokenizeLiteral("assistant\n")];
        }

        LlamaNative.ContextParameters parameters = _native.DefaultContextParameters();
        parameters.ContextSize = ContextTokens;
        parameters.BatchSize = BatchTokens;
        parameters.MicroBatchSize = BatchTokens;
        parameters.SequenceCount = 1;
        parameters.Threads = Math.Min(Environment.ProcessorCount, _useGpu ? 4 : 8);
        parameters.BatchThreads = parameters.Threads;
        lock (_native.ModelLoadGate)
        {
            token.ThrowIfCancellationRequested();
            using var diagnostics = _useGpu ? new LlamaNative.GpuDiagnostics(_native) : null;
            _context = _native.ContextCreate(_model, parameters);
            token.ThrowIfCancellationRequested();
            const string message = "无法创建本地翻译上下文。";
            if (_context == 0) throw diagnostics?.LoadError(message) ?? new MangaTranslationException(message);
        }
        _memory = _native.GetMemory(_context);
        _batchSize = (int)Math.Min(_native.GetBatchSize(_context), BatchTokens);
        _promptCapacity = (int)Math.Min(_native.GetContextSize(_context), ContextTokens) - OutputTokens;
        if (_memory == 0 || _batchSize < 1 || _promptCapacity < 4)
            throw new MangaTranslationException("本地翻译模型的上下文不可用。");
    }

    private int[] TokenizeLiteral(string text)
    {
        byte[] input = Encoding.UTF8.GetBytes(text);
        Span<int> tokens = stackalloc int[256];
        int count = TokenizeText(input, tokens);
        return tokens[..count].ToArray();
    }

    private int TokenizeText(ReadOnlySpan<byte> input, Span<int> tokens)
    {
        // 区域原文和参考文本始终按普通文字处理，防止被解释成模板控制标记。
        fixed (byte* source = input)
        fixed (int* target = tokens)
        {
            int count = _native.Tokenize(_vocabulary, source, input.Length, target, tokens.Length, 0, 0);
            if (count < 0 || count > tokens.Length) throw new MangaTranslationRegionLimitException();
            return count;
        }
    }

    private int ReadSpecialToken(ReadOnlySpan<byte> marker)
    {
        int id;
        fixed (byte* input = marker)
            if (_native.Tokenize(_vocabulary, input, marker.Length, &id, 1, 0, 1) == 1) return id;
        throw new MangaTranslationException("本地翻译模型的对话标记不兼容。", requiresSetup: true);
    }

    internal string Translate(string text, string context, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text))
            throw new MangaTranslationException("当前对白为空。");
        if (text.Length > ContextTokens) throw new MangaTranslationRegionLimitException();
        if (!_useGpu) return TranslateRegion(text, context, token);

        lock (_native.ModelLoadGate)
        {
            using var diagnostics = new LlamaNative.GpuDiagnostics(_native);
            try { return TranslateRegion(text, context, token); }
            catch (MangaTranslationException ex) when (diagnostics.Failure.HasValue)
            {
                token.ThrowIfCancellationRequested();
                throw new MangaGpuException(diagnostics.Failure.Value, ex.Message, ex);
            }
        }
    }

    private string TranslateRegion(string text, string context, CancellationToken token)
    {
        int[] prompt = ArrayPool<int>.Shared.Rent(_promptCapacity);
        try
        {
            Span<int> tokens = prompt.AsSpan(0, _promptCapacity);
            _prefix.CopyTo(tokens);
            Span<int> content = tokens.Slice(_prefix.Length, tokens.Length - _prefix.Length - _suffix.Length);
            int count;
            try { count = TokenizeText(Encoding.UTF8.GetBytes(CreateInput(text, context)), content); }
            catch (MangaTranslationRegionLimitException) when (context.Length > 0 && !_contextModel)
            {
                count = TokenizeText(Encoding.UTF8.GetBytes(CreateInput(text, "")), content);
            }
            if (count == 0) throw new MangaTranslationRegionLimitException();
            _suffix.CopyTo(tokens[(_prefix.Length + count)..]);

            _native.ClearMemory(_memory, 0);
            ReadOnlySpan<int> pending = tokens[..(_prefix.Length + count + _suffix.Length)];
            while (!pending.IsEmpty)
            {
                int length = Math.Min(pending.Length, _batchSize);
                Decode(pending[..length], token);
                pending = pending[length..];
            }

            return Generate(token);
        }
        finally { ArrayPool<int>.Shared.Return(prompt, clearArray: true); }
    }

    private string CreateInput(string text, string context)
    {
        if (_contextModel)
            return context.Length == 0 ? $"当前日语对白：\n{text}" :
                $"参考语境（仅供理解）：\n{context}\n\n当前日语对白：\n{text}";
        string instruction = _mangaModel
            ? "Translate this Japanese manga line into natural Simplified Chinese. Preserve meaning, tone, names and sound effects. Output only the translation.\n\n"
            : "";
        return context.Length == 0 ? instruction + text : instruction +
            $"Reference only. Do not translate or repeat the reference.\n{context}\n\nCurrent Japanese line:\n{text}";
    }

    private void Decode(ReadOnlySpan<int> input, CancellationToken token)
    {
        // 原生中断回调只支持 CPU。在每批 Vulkan 提交和每个译文令牌的前后观察取消。
        token.ThrowIfCancellationRequested();
        int result;
        fixed (int* pointer = input) result = _native.Decode(_context, _native.BatchGetOne(pointer, input.Length));
        token.ThrowIfCancellationRequested();
        if (result != 0) throw new MangaTranslationException("本地翻译推理失败。");
    }

    private string Generate(CancellationToken token)
    {
        nint sampler = _native.SamplerChainCreate(new LlamaNative.SamplerParameters { NoPerf = 1 });
        if (sampler == 0) throw new MangaTranslationException("无法创建本地翻译采样器。");
        try
        {
            AddSampler(sampler, _native.SamplerPenalties(_native.GetVocabularySize(_vocabulary), 64, _contextModel ? 1.02f : _mangaModel ? 1.05f : 1.25f, 0, 0));
            AddSampler(sampler, _native.SamplerTopK(20));
            AddSampler(sampler, _native.SamplerTopP(_mangaModel ? 0.6f : 0.9f, 1));
            AddSampler(sampler, _native.SamplerTemperature(_contextModel ? 0.2f : _mangaModel ? 0.15f : 0.7f));
            AddSampler(sampler, _native.SamplerDistribution(_contextModel ? 20261127u : (uint)RandomNumberGenerator.GetInt32(int.MaxValue)));

            Span<int> output = stackalloc int[OutputTokens];
            for (int count = 0; count < output.Length; count++)
            {
                token.ThrowIfCancellationRequested();
                int id = _native.SamplerSample(sampler, _context, -1);
                if (_native.IsEndOfGeneration(_vocabulary, id) != 0 || id == _turnStart)
                {
                    string result = DecodeOutput(output[..count]);
                    if (_contextModel && result.Trim('【', '】') == "待复核") throw new MangaTranslationRegionLimitException(result);
                    if (!_mangaModel && result.Trim().Contains('\n')) throw new MangaTranslationRegionLimitException(result);
                    return result;
                }
                output[count] = id;
                if (count + 1 < output.Length) Decode(output.Slice(count, 1), token);
            }
            throw new MangaTranslationRegionLimitException(DecodeOutput(output));
        }
        finally { _native.SamplerFree(sampler); }
    }

    private void AddSampler(nint chain, nint sampler)
    {
        if (sampler == 0) throw new MangaTranslationException("无法创建本地翻译采样器。");
        _native.SamplerChainAdd(chain, sampler);
    }

    private string DecodeOutput(ReadOnlySpan<int> output)
    {
        if (output.IsEmpty) throw new MangaTranslationRegionLimitException();
        byte[] bytes = ArrayPool<byte>.Shared.Rent(OutputBytes);
        try
        {
            int length;
            fixed (int* tokenIds = output)
            fixed (byte* data = bytes)
                length = _native.Detokenize(_vocabulary, tokenIds, output.Length, data, OutputBytes, 1, 0);
            if (length <= 0 || length > OutputBytes)
                throw new MangaTranslationException("本地翻译结果为空或超出长度上限。");
            string text = StrictUtf8.GetString(bytes, 0, length).Trim();
            return text.Length > 0 ? text : throw new MangaTranslationException("本地翻译结果为空。");
        }
        catch (DecoderFallbackException) { throw new MangaTranslationException("本地翻译结果的字符编码不完整。"); }
        finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte CheckModelProgress(float progress, nint statePointer)
    {
        try
        {
            return GCHandle.FromIntPtr(statePointer).Target is ModelLoadState state && !state.Token.IsCancellationRequested
                ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_context != 0)
            {
                _native.Synchronize(_context);
                _native.ContextFree(_context);
            }
        }
        finally
        {
            try
            {
                if (_model != 0) _native.ModelFree(_model);
            }
            finally
            {
                NativeMemory.Free(_devices);
                if (_loadStateHandle.IsAllocated) _loadStateHandle.Free();
                _modelFile?.Dispose();
            }
        }
    }

    private sealed class ModelLoadState(CancellationToken token)
    {
        internal CancellationToken Token { get; } = token;
    }
}
