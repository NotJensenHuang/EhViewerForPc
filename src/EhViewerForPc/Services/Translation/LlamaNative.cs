using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using System.Text;

namespace EhViewerForPc.Services;

// 绑定打包的 llama.cpp b12650 Windows x64 C ABI。其他构建可能改变按值传递的结构体。
internal sealed unsafe partial class LlamaNative
{
    private const uint SearchDllLoadDirectory = 0x00000100;
    private const uint SearchSystem32 = 0x00000800;
    private const uint PfAvx2InstructionsAvailable = 40;
    private const ulong XStateSseAndAvx = (1UL << 1) | (1UL << 2);
    private const string GpuUnavailable = "没有可用的 Vulkan GPU。请检查显卡和 Vulkan 驱动后重试。";
    private const string CpuBackend = "ggml-cpu-x64.dll";
    private const string Avx2CpuBackend = "ggml-cpu-haswell.dll";
    private const string VulkanBackend = "ggml-vulkan.dll";
    private static readonly object InitializationGate = new();
    private static Lazy<LlamaNative>? _instance;
    private static string? _directory;

    private readonly nint _llama;
    private readonly nint _ggml;
    private readonly nint _ggmlBase;
    private readonly Lazy<(nint Device, string Name, string Description)> _vulkan;
    private readonly Lazy<MultimodalApi> _multimodal;

    internal static LlamaNative Get(string runtimeDirectory)
    {
        string directory = Path.GetFullPath(Path.Combine(runtimeDirectory, "gguf"));
        Lazy<LlamaNative> instance;
        lock (InitializationGate)
        {
            if (_directory is not null && !string.Equals(directory, _directory, StringComparison.OrdinalIgnoreCase))
                throw new MangaTranslationException("本地翻译原生运行时目录已变化，请重启应用。", requiresSetup: true);
            _directory ??= directory;
            instance = _instance ??= new Lazy<LlamaNative>(() => new LlamaNative(directory));
        }
        return instance.Value;
    }

    private LlamaNative(string directory)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new MangaTranslationException("本地漫画翻译需要 Windows x64。", requiresSetup: true);

        try
        {
            // ggml 全局插件注册表持有模块中的指针，模块随进程释放。
            // llama_version 只返回 1.0.0-dev，通过发行文件的 SHA-256 锁定 ABI。
            LoadApprovedModule(directory, "libomp.dll", "1E4222F195D84E7355109D778E751DFE3C085E42C947F7FE3D7853181329DD40");
            _ggmlBase = LoadApprovedModule(directory, "ggml-base.dll", "3B40939B79E2BA84F461BE056096E25D60AAB3934FA6AA5B8AFBEB0B53738DAE");
            _ggml = LoadApprovedModule(directory, "ggml.dll", "D118CC2158498F778671F5878B6233EDC2F7ED16A9827AD820264841E30331E9");
            _llama = LoadApprovedModule(directory, "llama.dll", "AE7CBC2D161B47A29D15C5B9CA2B0C157629173ED7CED00F4B301E2B5003491D");

            LoadBackendModule = (delegate* unmanaged[Cdecl]<byte*, nint>)Export(_ggml, "ggml_backend_load");
            LoadCpu(directory);

            _vulkan = new(() => LoadVulkan(directory));
            _multimodal = new Lazy<MultimodalApi>(() => LoadMultimodal(directory));
            ((delegate* unmanaged[Cdecl]<void>)Export(_llama, "llama_backend_init"))();

            DefaultModelParameters = (delegate* unmanaged[Cdecl]<ModelParameters>)Export(_llama, "llama_model_default_params");
            DefaultContextParameters = (delegate* unmanaged[Cdecl]<ContextParameters>)Export(_llama, "llama_context_default_params");
            ModelLoad = (delegate* unmanaged[Cdecl]<byte*, ModelParameters, nint>)Export(_llama, "llama_model_load_from_file");
            ModelFree = (delegate* unmanaged[Cdecl]<nint, void>)Export(_llama, "llama_model_free");
            ChatTemplate = (delegate* unmanaged[Cdecl]<nint, nint, nint>)Export(_llama, "llama_model_chat_template");
            GetVocabulary = (delegate* unmanaged[Cdecl]<nint, nint>)Export(_llama, "llama_model_get_vocab");
            GetBos = (delegate* unmanaged[Cdecl]<nint, int>)Export(_llama, "llama_vocab_bos");
            GetVocabularySize = (delegate* unmanaged[Cdecl]<nint, int>)Export(_llama, "llama_vocab_n_tokens");
            SetLog = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export(_llama, "llama_log_set");
            GetLog = (delegate* unmanaged[Cdecl]<nint*, nint*, void>)Export(_llama, "llama_log_get");
            ContextCreate = (delegate* unmanaged[Cdecl]<nint, ContextParameters, nint>)Export(_llama, "llama_init_from_model");
            ContextFree = (delegate* unmanaged[Cdecl]<nint, void>)Export(_llama, "llama_free");
            GetContextSize = (delegate* unmanaged[Cdecl]<nint, uint>)Export(_llama, "llama_n_ctx_seq");
            GetBatchSize = (delegate* unmanaged[Cdecl]<nint, uint>)Export(_llama, "llama_n_batch");
            GetMemory = (delegate* unmanaged[Cdecl]<nint, nint>)Export(_llama, "llama_get_memory");
            ClearMemory = (delegate* unmanaged[Cdecl]<nint, byte, void>)Export(_llama, "llama_memory_clear");
            Synchronize = (delegate* unmanaged[Cdecl]<nint, void>)Export(_llama, "llama_synchronize");
            BatchGetOne = (delegate* unmanaged[Cdecl]<int*, int, Batch>)Export(_llama, "llama_batch_get_one");
            Decode = (delegate* unmanaged[Cdecl]<nint, Batch, int>)Export(_llama, "llama_decode");
            Tokenize = (delegate* unmanaged[Cdecl]<nint, byte*, int, int*, int, byte, byte, int>)Export(_llama, "llama_tokenize");
            Detokenize = (delegate* unmanaged[Cdecl]<nint, int*, int, byte*, int, byte, byte, int>)Export(_llama, "llama_detokenize");
            IsEndOfGeneration = (delegate* unmanaged[Cdecl]<nint, int, byte>)Export(_llama, "llama_vocab_is_eog");
            SamplerChainCreate = (delegate* unmanaged[Cdecl]<SamplerParameters, nint>)Export(_llama, "llama_sampler_chain_init");
            SamplerChainAdd = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export(_llama, "llama_sampler_chain_add");
            SamplerPenalties = (delegate* unmanaged[Cdecl]<int, int, float, float, float, nint>)Export(_llama, "llama_sampler_init_penalties");
            SamplerTopK = (delegate* unmanaged[Cdecl]<int, nint>)Export(_llama, "llama_sampler_init_top_k");
            SamplerTopP = (delegate* unmanaged[Cdecl]<float, nuint, nint>)Export(_llama, "llama_sampler_init_top_p");
            SamplerTemperature = (delegate* unmanaged[Cdecl]<float, nint>)Export(_llama, "llama_sampler_init_temp");
            SamplerDistribution = (delegate* unmanaged[Cdecl]<uint, nint>)Export(_llama, "llama_sampler_init_dist");
            SamplerSample = (delegate* unmanaged[Cdecl]<nint, nint, int, int>)Export(_llama, "llama_sampler_sample");
            SamplerFree = (delegate* unmanaged[Cdecl]<nint, void>)Export(_llama, "llama_sampler_free");
        }
        catch (EntryPointNotFoundException)
        {
            throw new MangaTranslationException("本地翻译原生运行时接口不完整，请重新获取应用。", requiresSetup: true);
        }
    }

    private void LoadCpu(string directory)
    {
        if (SupportsAvx2CpuBackend() && File.Exists(Path.Combine(directory, Avx2CpuBackend)))
        {
            LoadApprovedModule(directory, Avx2CpuBackend, "045171C0E33A15E22EA489C2D9B4C027B1EE3BB2C8AC72EC550CC234B183A9F0");
            if (LoadBackend(LoadBackendModule, directory, Avx2CpuBackend) != 0) return;
        }

        LoadApprovedModule(directory, CpuBackend, "A7551A9DCE5E64D1BC5EE37E452169E30D16A06EE27572024453C28AB4C1181D");
        if (LoadBackend(LoadBackendModule, directory, CpuBackend) == 0)
            throw new MangaTranslationException("无法加载本地翻译的基础计算组件。", requiresSetup: true);
    }

    private static bool SupportsAvx2CpuBackend()
    {
        // NativeAOT 的高级托管指令集静态选定。加载优化 DLL 前直接查 CPU 与 Windows 保存的扩展寄存器。
        const int leaf1Requirements = (1 << 12) | (1 << 20) | (1 << 27) | (1 << 28) | (1 << 29);
        const int leaf7Requirements = (1 << 5) | (1 << 8);
        return X86Base.IsSupported && IsProcessorFeaturePresent(PfAvx2InstructionsAvailable) != 0 &&
            (GetEnabledXStateFeatures() & XStateSseAndAvx) == XStateSseAndAvx &&
            X86Base.CpuId(0, 0).Eax >= 7 &&
            (X86Base.CpuId(1, 0).Ecx & leaf1Requirements) == leaf1Requirements && // FMA、SSE4.2、OSXSAVE、AVX、F16C
            (X86Base.CpuId(7, 0).Ebx & leaf7Requirements) == leaf7Requirements; // AVX2、BMI2
    }

    private (nint, string, string) LoadVulkan(string directory)
    {
        lock (ModelLoadGate)
        {
            if (!File.Exists(Path.Combine(directory, VulkanBackend)))
                throw new MangaGpuException(MangaGpuFailure.Unavailable, GpuUnavailable);
            LoadApprovedModule(directory, VulkanBackend, "F1B8E7177C1552A5B616A51B98463CABB8BFD1E18AFB4E4E9F7200F8D1CCA5CA", gpu: true);
            nint registration = LoadBackend(LoadBackendModule, directory, VulkanBackend);
            if (registration == 0) throw new MangaGpuException(MangaGpuFailure.Unavailable, GpuUnavailable);
            nint device = SelectVulkanDevice(registration);
            string name = Marshal.PtrToStringUTF8(((delegate* unmanaged[Cdecl]<nint, nint>)
                Export(_ggmlBase, "ggml_backend_dev_name"))(device)) ?? "Vulkan";
            string description = Marshal.PtrToStringUTF8(((delegate* unmanaged[Cdecl]<nint, nint>)
                Export(_ggmlBase, "ggml_backend_dev_description"))(device)) ?? name;
            return (device, name, description);
        }
    }

    private nint SelectVulkanDevice(nint registration)
    {
        var getCount = (delegate* unmanaged[Cdecl]<nint, nuint>)Export(_ggmlBase, "ggml_backend_reg_dev_count");
        var getDevice = (delegate* unmanaged[Cdecl]<nint, nuint, nint>)Export(_ggmlBase, "ggml_backend_reg_dev_get");
        var getType = (delegate* unmanaged[Cdecl]<nint, int>)Export(_ggmlBase, "ggml_backend_dev_type");
        var getMemory = (delegate* unmanaged[Cdecl]<nint, nuint*, nuint*, void>)Export(_ggmlBase, "ggml_backend_dev_memory");
        nint bestDevice = 0;
        bool bestIsDiscrete = false;
        nuint bestAvailable = 0;
        for (nuint i = 0, count = getCount(registration); i < count; i++)
        {
            nint device = getDevice(registration, i);
            int type = getType(device);
            if (type is not (1 or 2)) continue; // GGML_BACKEND_DEVICE_TYPE_GPU / IGPU
            bool discrete = type == 1;
            nuint available, total;
            getMemory(device, &available, &total);
            if (bestDevice != 0 && (bestIsDiscrete && !discrete || bestIsDiscrete == discrete && available <= bestAvailable))
                continue;
            bestDevice = device;
            bestIsDiscrete = discrete;
            bestAvailable = available;
        }
        return bestDevice != 0 ? bestDevice : throw new MangaGpuException(MangaGpuFailure.Unavailable, GpuUnavailable);
    }

    private static nint LoadBackend(delegate* unmanaged[Cdecl]<byte*, nint> load, string directory, string name)
    {
        byte[] path = Encoding.UTF8.GetBytes(Path.Combine(directory, name) + '\0');
        fixed (byte* nativePath = path) return load(nativePath);
    }

    private static nint LoadApprovedModule(string directory, string name, string expectedHash, bool gpu = false)
    {
        string path = Path.Combine(directory, name);
        if (!MangaTranslationBackendService.IsLocalFile(path))
            throw new MangaTranslationException("本地翻译原生文件不完整，请重新获取应用。", requiresSetup: true);

        // 在 ggml 按绝对路径注册之前，先以受限 DLL 搜索路径加载已校验的模块。
        nint existing = GetModuleHandle(name);
        if (existing != 0)
        {
            Span<char> buffer = stackalloc char[1024];
            fixed (char* pointer = buffer)
            {
                uint length = GetModuleFileName(existing, pointer, (uint)buffer.Length);
                if (length == 0 || length >= buffer.Length ||
                    !buffer[..(int)length].Equals(path.AsSpan(), StringComparison.OrdinalIgnoreCase))
                    throw new MangaTranslationException("本地翻译原生组件与已加载的同名组件冲突。", requiresSetup: true);
            }
        }
        nint module;
        try
        {
            using FileStream file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexString(SHA256.HashData(file)) != expectedHash)
                throw new MangaTranslationException("本地翻译原生组件校验失败，请重新获取应用。", requiresSetup: true);
            module = LoadLibraryEx(path, 0, SearchDllLoadDirectory | SearchSystem32);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MangaTranslationException("无法读取本地翻译原生组件，请重新获取应用。", requiresSetup: true);
        }
        if (module == 0)
        {
            if (gpu) throw new MangaGpuException(MangaGpuFailure.Unavailable, GpuUnavailable);
            throw new MangaTranslationException("无法加载本地翻译原生组件，请重新获取应用。", requiresSetup: true);
        }
        return module;
    }

    private static nint Export(nint library, string name) => NativeLibrary.GetExport(library, name);

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LoadLibraryEx(string fileName, nint file, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetModuleHandle(string name);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleFileNameW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetModuleFileName(nint module, char* buffer, uint length);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsProcessorFeaturePresent(uint feature);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial ulong GetEnabledXStateFeatures();

    internal nint Device => _vulkan.Value.Device;
    internal string DeviceName => _vulkan.Value.Name;
    internal string DeviceDescription => _vulkan.Value.Description;
    internal MultimodalApi Multimodal => _multimodal.Value;
    internal object ModelLoadGate { get; } = new();
    private readonly delegate* unmanaged[Cdecl]<byte*, nint> LoadBackendModule;
    internal readonly delegate* unmanaged[Cdecl]<ModelParameters> DefaultModelParameters;
    internal readonly delegate* unmanaged[Cdecl]<ContextParameters> DefaultContextParameters;
    internal readonly delegate* unmanaged[Cdecl]<byte*, ModelParameters, nint> ModelLoad;
    internal readonly delegate* unmanaged[Cdecl]<nint, void> ModelFree;
    internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint> ChatTemplate;
    internal readonly delegate* unmanaged[Cdecl]<nint, nint> GetVocabulary;
    internal readonly delegate* unmanaged[Cdecl]<nint, int> GetBos;
    internal readonly delegate* unmanaged[Cdecl]<nint, int> GetVocabularySize;
    internal readonly delegate* unmanaged[Cdecl]<nint, nint, void> SetLog;
    internal readonly delegate* unmanaged[Cdecl]<nint*, nint*, void> GetLog;
    internal readonly delegate* unmanaged[Cdecl]<nint, ContextParameters, nint> ContextCreate;
    internal readonly delegate* unmanaged[Cdecl]<nint, void> ContextFree;
    internal readonly delegate* unmanaged[Cdecl]<nint, uint> GetContextSize;
    internal readonly delegate* unmanaged[Cdecl]<nint, uint> GetBatchSize;
    internal readonly delegate* unmanaged[Cdecl]<nint, nint> GetMemory;
    internal readonly delegate* unmanaged[Cdecl]<nint, byte, void> ClearMemory;
    internal readonly delegate* unmanaged[Cdecl]<nint, void> Synchronize;
    internal readonly delegate* unmanaged[Cdecl]<int*, int, Batch> BatchGetOne;
    internal readonly delegate* unmanaged[Cdecl]<nint, Batch, int> Decode;
    internal readonly delegate* unmanaged[Cdecl]<nint, byte*, int, int*, int, byte, byte, int> Tokenize;
    internal readonly delegate* unmanaged[Cdecl]<nint, int*, int, byte*, int, byte, byte, int> Detokenize;
    internal readonly delegate* unmanaged[Cdecl]<nint, int, byte> IsEndOfGeneration;
    internal readonly delegate* unmanaged[Cdecl]<SamplerParameters, nint> SamplerChainCreate;
    internal readonly delegate* unmanaged[Cdecl]<nint, nint, void> SamplerChainAdd;
    internal readonly delegate* unmanaged[Cdecl]<int, int, float, float, float, nint> SamplerPenalties;
    internal readonly delegate* unmanaged[Cdecl]<int, nint> SamplerTopK;
    internal readonly delegate* unmanaged[Cdecl]<float, nuint, nint> SamplerTopP;
    internal readonly delegate* unmanaged[Cdecl]<float, nint> SamplerTemperature;
    internal readonly delegate* unmanaged[Cdecl]<uint, nint> SamplerDistribution;
    internal readonly delegate* unmanaged[Cdecl]<nint, nint, int, int> SamplerSample;
    internal readonly delegate* unmanaged[Cdecl]<nint, void> SamplerFree;

    // 原生默认值初始化整个结构体，未覆写的字段按原值传回原生接口。
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    internal struct ModelParameters
    {
        [FieldOffset(0)] internal nint Devices;
        [FieldOffset(16)] internal int GpuLayers;
        [FieldOffset(48)] internal nint ProgressCallback;
        [FieldOffset(56)] internal nint ProgressData;
    }

    [StructLayout(LayoutKind.Explicit, Size = 176)]
    internal struct ContextParameters
    {
        [FieldOffset(0)] internal uint ContextSize;
        [FieldOffset(4)] internal uint BatchSize;
        [FieldOffset(8)] internal uint MicroBatchSize;
        [FieldOffset(12)] internal uint SequenceCount;
        [FieldOffset(28)] internal int Threads;
        [FieldOffset(32)] internal int BatchThreads;
    }

    [StructLayout(LayoutKind.Explicit, Size = 56)]
    internal struct Batch { }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SamplerParameters { internal byte NoPerf; }
}
