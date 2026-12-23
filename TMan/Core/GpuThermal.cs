using System.Runtime.InteropServices;
using TMan.Native;

namespace TMan.Core;

/// <summary>
/// GPU temperature from the display driver: D3DKMT adapter performance data (KMTQAITYPE_ADAPTERPERFDATA), the source
/// the stock Task Manager uses. Discrete GPUs with a WDDM 2.5+ driver report it; integrated ones usually give 0.
/// </summary>
public sealed unsafe partial class GpuThermal : IDisposable
{
    private const int AdapterPerfData = 62;
    private readonly Dictionary<string, uint> _handles = new(); // LuidKey → D3DKMT adapter handle (0 = cannot open)

    /// <summary>°C, or NaN when the driver gives no temperature (integrated GPU, adapter powered down, old driver).</summary>
    public double Read(DxgiAdapter a)
    {
        try
        {
            if (!_handles.TryGetValue(a.LuidKey, out uint h))
            {
                var open = new OpenAdapterFromLuid { LuidLow = a.LuidLow, LuidHigh = a.LuidHigh };
                h = D3DKMTOpenAdapterFromLuid(ref open) == 0 ? open.Adapter : 0;
                _handles[a.LuidKey] = h;
            }
            if (h == 0) return double.NaN;
            var perf = new AdapterPerf();
            var q = new QueryAdapterInfo { Adapter = h, Type = AdapterPerfData, Data = (IntPtr)(&perf), Size = (uint)sizeof(AdapterPerf) };
            if (D3DKMTQueryAdapterInfo(ref q) != 0) return double.NaN;
            return perf.Temperature is > 0 and < 1500 ? perf.Temperature / 10.0 : double.NaN; // deci-°C
        }
        catch { return double.NaN; }
    }

    public void Dispose()
    {
        foreach (uint h in _handles.Values)
            if (h != 0) { uint c = h; D3DKMTCloseAdapter(ref c); }
        _handles.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapterFromLuid { public uint LuidLow; public int LuidHigh; public uint Adapter; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapterInfo { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }

    // D3DKMT_ADAPTER_PERFDATA
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterPerf
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature;
        public byte PowerStateOverride;
    }

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTOpenAdapterFromLuid(ref OpenAdapterFromLuid p);

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTQueryAdapterInfo(ref QueryAdapterInfo p);

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTCloseAdapter(ref uint p); // D3DKMT_CLOSEADAPTER holds just the handle
}
