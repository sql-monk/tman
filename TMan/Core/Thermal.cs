using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TMan.Native;

namespace TMan.Core;

/// <summary>
/// CPU temperature without a kernel driver of our own. Windows has no public API for the real CPU sensor: it sits in
/// MSRs that only a driver can read. Sources, tried on every read in this order:
///  1. Core Temp, if it is running: its shared memory (<c>CoreTempMappingObject</c>, a documented interface) has
///     the temperature of every physical core, read by Core Temp's own driver.
///  2. ASUS ATK ACPI (<c>\\.\ATKACPI</c>, the interface Armoury Crate uses): the real package temperature on ASUS
///     laptops, no admin rights needed. Only the read-only DSTS ("get device status") method is ever called.
///  3. ACPI thermal zones (perf counter "Thermal Zone Information"): on many machines a board or skin sensor,
///     on some a constant 28 °C placeholder, which is ignored.
/// </summary>
public sealed partial class CpuThermal : IDisposable
{
    private const uint AtkControl = 0x0022240C;
    private const uint Dsts = 0x53545344;         // 'DSTS': get device status (read only)
    private const uint AtkCpuTemp = 0x00120094;
    private const uint FileMapRead = 4;

    private SafeFileHandle? _atk;
    private PdhQuery? _pdh;
    private PdhCounter? _zones;
    private readonly int[] _logicalToCore = LogicalToCore();

    /// <summary>Where the last value came from, for display; empty when this machine has no usable sensor.</summary>
    public string Source { get; private set; } = "";

    public CpuThermal()
    {
        try
        {
            var h = CreateFileW(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (!h.IsInvalid)
            {
                _atk = h;
                if (double.IsNaN(ReadAtk())) { _atk.Dispose(); _atk = null; }
            }
            else h.Dispose();
        }
        catch { _atk = null; }

        if (_atk == null)
        {
            _pdh = new PdhQuery();
            _zones = _pdh.Add(@"\Thermal Zone Information(*)\High Precision Temperature");
            if (_zones == null || double.IsNaN(ReadZones())) { _pdh.Dispose(); _pdh = null; _zones = null; }
        }
        Read(out _);
    }

    /// <summary>
    /// Hottest CPU temperature in °C, or NaN. <paramref name="perLogical"/> gets one value per logical processor
    /// (the temperature of its physical core) when the source knows the cores, else an empty array.
    /// </summary>
    public double Read(out double[] perLogical)
    {
        perLogical = [];
        try
        {
            double t = ReadCoreTemp(out perLogical);
            if (!double.IsNaN(t)) { Source = "Core Temp"; return t; }
            if (_atk != null) { Source = "ASUS ACPI"; return ReadAtk(); }
            if (_zones != null) { Source = "ACPI (термозона)"; return ReadZones(); }
        }
        catch { }
        Source = "";
        return double.NaN;
    }

    // ───────── Core Temp shared memory (CORE_TEMP_SHARED_DATA) ─────────
    // uiLoad[256] @0, uiTjMax[128] @1024, uiCoreCnt @1536, uiCPUCnt @1540, fTemp[256] @1544, …,
    // ucFahrenheit @2684, ucDeltaToTjMax @2685. Opened and closed on every read, so a Core Temp that has quit
    // is noticed at once instead of leaving its last values frozen in a view we hold.
    private double ReadCoreTemp(out double[] perLogical)
    {
        perLogical = [];
        IntPtr h = OpenFileMappingW(FileMapRead, false, "CoreTempMappingObject");
        if (h == IntPtr.Zero) return double.NaN;
        try
        {
            IntPtr v = MapViewOfFile(h, FileMapRead, 0, 0, 0);
            if (v == IntPtr.Zero) return double.NaN;
            try
            {
                int cores = Marshal.ReadInt32(v, 1536), cpus = Math.Max(1, Marshal.ReadInt32(v, 1540));
                int n = Math.Min(256, cores * cpus);
                if (cores <= 0 || n <= 0) return double.NaN;
                bool fahrenheit = Marshal.ReadByte(v, 2684) != 0, delta = Marshal.ReadByte(v, 2685) != 0;
                var core = new double[n];
                double hottest = double.NaN;
                for (int i = 0; i < n; i++)
                {
                    double raw = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(v, 1544 + 4 * i));
                    double tjMax = Marshal.ReadInt32(v, 1024 + 4 * Math.Min(127, i / cores));
                    double c = delta ? tjMax - (fahrenheit ? raw * 5 / 9 : raw) : fahrenheit ? (raw - 32) * 5 / 9 : raw;
                    core[i] = c is > 0 and < 150 ? c : double.NaN;
                    if (!double.IsNaN(core[i]) && !(core[i] <= hottest)) hottest = core[i];
                }
                // Core Temp lists cores in the order Windows enumerates them; map only when the counts agree.
                if (_logicalToCore.Length > 0 && _logicalToCore.Max() == n - 1)
                    perLogical = _logicalToCore.Select(ci => core[ci]).ToArray();
                return hottest;
            }
            finally { UnmapViewOfFile(v); }
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Physical core index of every logical processor (group 0 numbering), from the CPU topology.</summary>
    private static int[] LogicalToCore()
    {
        try
        {
            int len = 0;
            GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, IntPtr.Zero, ref len);
            if (len <= 0) return [];
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return [];
                var map = new SortedDictionary<int, int>();
                int core = 0;
                for (int off = 0; off < len; core++)
                {
                    IntPtr p = buf + off;
                    int size = Marshal.ReadInt32(p, 4);
                    int groups = Marshal.ReadInt16(p, 30);
                    for (int g = 0; g < groups; g++)
                    {
                        ulong mask = (ulong)Marshal.ReadInt64(p, 32 + g * 16);
                        int group = Marshal.ReadInt16(p, 40 + g * 16);
                        for (int b = 0; b < 64; b++)
                            if ((mask & (1UL << b)) != 0) map[group * 64 + b] = core;
                    }
                    if (size <= 0) break;
                    off += size;
                }
                // Dense 0..N-1 only; anything else (several groups, gaps) means no per-core mapping.
                return map.Count > 0 && map.Keys.Last() == map.Count - 1 ? map.Values.ToArray() : [];
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return []; }
    }

    // ───────── ASUS ATK ACPI ─────────
    private double ReadAtk()
    {
        var inBuf = new byte[16];
        BitConverter.GetBytes(Dsts).CopyTo(inBuf, 0);
        BitConverter.GetBytes(8u).CopyTo(inBuf, 4);
        BitConverter.GetBytes(AtkCpuTemp).CopyTo(inBuf, 8);
        var outBuf = new byte[16];
        if (!DeviceIoControl(_atk!, AtkControl, inBuf, inBuf.Length, outBuf, outBuf.Length, out _, IntPtr.Zero))
            return double.NaN;
        // 0x0001xxxx = "present" flag + value in °C; anything else means the device is not supported.
        uint raw = BitConverter.ToUInt32(outBuf, 0);
        int t = (int)(raw & 0xFFFF);
        return (raw & 0xFFFF0000) == 0x00010000 && t is > 0 and < 125 ? t : double.NaN;
    }

    // ───────── ACPI thermal zones ─────────
    private double ReadZones()
    {
        if (!_pdh!.Collect()) return double.NaN;
        double best = double.NaN;
        foreach (var kv in _zones!.Values)
        {
            double dk = kv.Value; // tenths of a kelvin
            if (dk is >= 3009 and <= 3013) continue; // 27.8–28.2 °C: the firmware placeholder, not a sensor
            double c = dk / 10 - 273.15;
            if (c is > 0 and < 125 && !(c <= best)) best = c;
        }
        return best;
    }

    public void Dispose()
    {
        _atk?.Dispose();
        _atk = null;
        _pdh?.Dispose();
        _pdh = null;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int returned, IntPtr overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr OpenFileMappingW(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offsetHigh, uint offsetLow, nuint bytes);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnmapViewOfFile(IntPtr view);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr h);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref int length);
}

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
