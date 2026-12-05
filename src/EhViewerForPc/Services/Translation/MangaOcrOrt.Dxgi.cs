using System.Runtime.InteropServices;

namespace EhViewerForPc.Services;

internal sealed unsafe partial class MangaOcrOrt
{
    private static readonly Guid Factory1Id = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid Factory6Id = new("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
    private static readonly Guid Adapter1Id = new("29038f61-3839-4626-91fd-086879011a05");
    private static readonly Guid D3d12DeviceId = new("189819f1-1db6-4b57-be54-1821339b85f7");
    private const uint HighPerformance = 2;
    private const uint SoftwareAdapter = 2;
    private const uint FeatureLevel11 = 0xb000;

    private enum DxgiSlot
    {
        QueryInterface = 0,
        Release = 2,
        EnumAdapters = 7,
        GetDesc = 8,
        GetDesc1 = 10,
        EnumAdapters1 = 12,
        EnumAdapterByGpuPreference = 29,
    }

    // DXGI_ADAPTER_DESC1；DXGI_ADAPTER_DESC 具有相同前缀，末尾没有 Flags。
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription
    {
        internal fixed char Name[128];
        private uint Vendor, Device, Subsystem, Revision;
        internal nuint DedicatedVideoMemory;
        private nuint DedicatedSystemMemory, SharedSystemMemory;
        internal long Luid;
        internal uint Flags;
    }

    private sealed record DirectMlAdapter(int Ordinal, string Name);

    private static DirectMlAdapter SelectDirectMlAdapter()
    {
        nint factory = 0;
        nint preferred = 0;
        try
        {
            if (CreateDxgiFactory(in Factory1Id, &factory) < 0) throw UnavailableAdapter();
            Guid factory6 = Factory6Id;
            ((delegate* unmanaged<nint, Guid*, nint*, int>)ComAt(factory, DxgiSlot.QueryInterface))(
                factory, &factory6, &preferred);

            // ORT 的设备序号按 EnumAdapters 枚举，按 LUID 对应到 DXGI 的高性能顺序。
            var ordinals = new Dictionary<long, int>();
            for (int ordinal = 0; ; ordinal++)
            {
                nint adapter = 0;
                if (((delegate* unmanaged<nint, int, nint*, int>)ComAt(factory, DxgiSlot.EnumAdapters))(
                    factory, ordinal, &adapter) < 0) break;
                try
                {
                    AdapterDescription description;
                    if (((delegate* unmanaged<nint, AdapterDescription*, int>)ComAt(adapter, DxgiSlot.GetDesc))(
                        adapter, &description) >= 0) ordinals[description.Luid] = ordinal;
                }
                finally { ReleaseCom(adapter); }
            }

            DirectMlAdapter? best = null;
            nuint bestMemory = 0;
            for (int rank = 0; ; rank++)
            {
                nint adapter = 0;
                Guid adapter1 = Adapter1Id;
                int result = preferred == 0
                    ? ((delegate* unmanaged<nint, int, nint*, int>)ComAt(factory, DxgiSlot.EnumAdapters1))(factory, rank, &adapter)
                    : ((delegate* unmanaged<nint, int, uint, Guid*, nint*, int>)ComAt(preferred, DxgiSlot.EnumAdapterByGpuPreference))(
                        preferred, rank, HighPerformance, &adapter1, &adapter);
                if (result < 0) break;
                try
                {
                    AdapterDescription description;
                    if (((delegate* unmanaged<nint, AdapterDescription*, int>)ComAt(adapter, DxgiSlot.GetDesc1))(
                            adapter, &description) < 0 || (description.Flags & SoftwareAdapter) != 0 ||
                        !ordinals.TryGetValue(description.Luid, out int ordinal) ||
                        CreateD3d12Device(adapter, FeatureLevel11, in D3d12DeviceId, null) < 0) continue;
                    if (best is null || description.DedicatedVideoMemory > bestMemory)
                    {
                        var name = new ReadOnlySpan<char>(description.Name, 128);
                        int terminator = name.IndexOf('\0');
                        best = new DirectMlAdapter(ordinal, (terminator >= 0 ? name[..terminator] : name).ToString());
                        bestMemory = description.DedicatedVideoMemory;
                    }
                    if (preferred != 0) break;
                }
                finally { ReleaseCom(adapter); }
            }
            return best ?? throw UnavailableAdapter();
        }
        finally
        {
            ReleaseCom(preferred);
            ReleaseCom(factory);
        }
    }

    private static MangaGpuException UnavailableAdapter() =>
        new(MangaGpuFailure.Unavailable, "没有可用于 DirectML 的 Direct3D 12 硬件显卡。");

    private static nint ComAt(nint instance, DxgiSlot slot) => (*(nint**)instance)[(int)slot];

    private static void ReleaseCom(nint instance)
    {
        if (instance != 0) ((delegate* unmanaged<nint, uint>)ComAt(instance, DxgiSlot.Release))(instance);
    }

    [LibraryImport("dxgi.dll", EntryPoint = "CreateDXGIFactory1")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateDxgiFactory(in Guid id, nint* factory);

    [LibraryImport("d3d12.dll", EntryPoint = "D3D12CreateDevice")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateD3d12Device(nint adapter, uint featureLevel, in Guid id, nint* device);
}
