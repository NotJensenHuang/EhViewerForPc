using System.Runtime.InteropServices;

namespace EhViewerForPc.Services;

internal sealed unsafe partial class LlamaNative
{
    private MultimodalApi LoadMultimodal(string directory)
    {
        try
        {
            nint mtmd = LoadApprovedModule(directory, "mtmd.dll", "18CA51589DA943764E3DE8673ECCA3539D1D72BB6A881E1626EE0702847E6345");
            return new MultimodalApi(_llama, mtmd);
        }
        catch (EntryPointNotFoundException)
        {
            throw new MangaTranslationException("本地漫画识别的原生接口不完整，请重新获取应用。", requiresSetup: true);
        }
    }

    internal sealed class MultimodalApi(nint llama, nint mtmd)
    {
        internal readonly delegate* unmanaged[Cdecl]<VisionParameters> DefaultParameters =
            (delegate* unmanaged[Cdecl]<VisionParameters>)Export(mtmd, "mtmd_context_params_default");
        internal readonly delegate* unmanaged[Cdecl]<byte*, nint, VisionParameters, nint> Initialize =
            (delegate* unmanaged[Cdecl]<byte*, nint, VisionParameters, nint>)Export(mtmd, "mtmd_init_from_file");
        internal readonly delegate* unmanaged[Cdecl]<nint, byte> SupportsVision =
            (delegate* unmanaged[Cdecl]<nint, byte>)Export(mtmd, "mtmd_support_vision");
        internal readonly delegate* unmanaged[Cdecl]<nint, void> Free =
            (delegate* unmanaged[Cdecl]<nint, void>)Export(mtmd, "mtmd_free");
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, void> SetLog =
            (delegate* unmanaged[Cdecl]<nint, nint, void>)Export(mtmd, "mtmd_log_set");
        internal readonly delegate* unmanaged[Cdecl]<uint, uint, byte*, nint> CreateBitmap =
            (delegate* unmanaged[Cdecl]<uint, uint, byte*, nint>)Export(mtmd, "mtmd_bitmap_init");
        internal readonly delegate* unmanaged[Cdecl]<nint, void> FreeBitmap =
            (delegate* unmanaged[Cdecl]<nint, void>)Export(mtmd, "mtmd_bitmap_free");
        internal readonly delegate* unmanaged[Cdecl]<nint> CreateChunks =
            (delegate* unmanaged[Cdecl]<nint>)Export(mtmd, "mtmd_input_chunks_init");
        internal readonly delegate* unmanaged[Cdecl]<nint, void> FreeChunks =
            (delegate* unmanaged[Cdecl]<nint, void>)Export(mtmd, "mtmd_input_chunks_free");
        internal readonly delegate* unmanaged[Cdecl]<nint, nuint> CountChunks =
            (delegate* unmanaged[Cdecl]<nint, nuint>)Export(mtmd, "mtmd_input_chunks_size");
        internal readonly delegate* unmanaged[Cdecl]<nint, nuint, nint> GetChunk =
            (delegate* unmanaged[Cdecl]<nint, nuint, nint>)Export(mtmd, "mtmd_input_chunks_get");
        internal readonly delegate* unmanaged[Cdecl]<nint, nuint> CountTokens =
            (delegate* unmanaged[Cdecl]<nint, nuint>)Export(mtmd, "mtmd_helper_get_n_tokens");
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, VisionInput*, nint*, nuint, int> Tokenize =
            (delegate* unmanaged[Cdecl]<nint, nint, VisionInput*, nint*, nuint, int>)Export(mtmd, "mtmd_tokenize");
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint, int, int, int, byte, int*, int> EvaluateChunk =
            (delegate* unmanaged[Cdecl]<nint, nint, nint, int, int, int, byte, int*, int>)Export(mtmd, "mtmd_helper_eval_chunk_single");
        internal readonly delegate* unmanaged[Cdecl]<nint, nint> CreateBatch =
            (delegate* unmanaged[Cdecl]<nint, nint>)Export(llama, "llama_batch_ext_init");
        internal readonly delegate* unmanaged[Cdecl]<nint, void> ClearBatch =
            (delegate* unmanaged[Cdecl]<nint, void>)Export(llama, "llama_batch_ext_clear");
        internal readonly delegate* unmanaged[Cdecl]<nint, void> FreeBatch =
            (delegate* unmanaged[Cdecl]<nint, void>)Export(llama, "llama_batch_ext_free");
        internal readonly delegate* unmanaged[Cdecl]<nint, int, int, int> AddToken =
            (delegate* unmanaged[Cdecl]<nint, int, int, int>)Export(llama, "llama_batch_ext_add_token");
        internal readonly delegate* unmanaged[Cdecl]<nint, int, int*, byte> SetPosition =
            (delegate* unmanaged[Cdecl]<nint, int, int*, byte>)Export(llama, "llama_batch_ext_set_pos");
        internal readonly delegate* unmanaged[Cdecl]<nint, int, byte, byte> SetOutputLogits =
            (delegate* unmanaged[Cdecl]<nint, int, byte, byte>)Export(llama, "llama_batch_ext_set_output_logits");
        internal readonly delegate* unmanaged[Cdecl]<nint, int, nint, int> Process =
            (delegate* unmanaged[Cdecl]<nint, int, nint, int>)Export(llama, "llama_process");
        internal readonly delegate* unmanaged[Cdecl]<nint> CreateGreedySampler =
            (delegate* unmanaged[Cdecl]<nint>)Export(llama, "llama_sampler_init_greedy");
    }

    [StructLayout(LayoutKind.Explicit, Size = 96)]
    internal struct VisionParameters
    {
        [FieldOffset(0)] internal byte UseGpu;
        [FieldOffset(8)] internal nint Device;
        [FieldOffset(16)] internal byte PrintTimings;
        [FieldOffset(20)] internal int Threads;
        [FieldOffset(44)] internal byte Warmup;
        [FieldOffset(80)] internal nint ProgressCallback;
        [FieldOffset(88)] internal nint ProgressData;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VisionInput
    {
        internal byte* Text;
        internal nuint TextLength;
        internal byte AddSpecial;
        internal byte ParseSpecial;
    }
}
