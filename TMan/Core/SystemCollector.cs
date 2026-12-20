using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using TMan.Native;
using static TMan.Native.NativeMethods;

namespace TMan.Core;

public sealed class DiskSample
{
    public int Number;
    public string Instance = "";
    public string Letters = "";
    public double Active, ReadBps, WriteBps, ReadIops, WriteIops, ResponseMs, Queue;
}

public sealed class NetSample
{
    public string Id = "", Name = "", Description = "";
    public NetworkInterfaceType Type;
    public long Speed;
    public double SendBps, RecvBps, PacketsSentPerSec, PacketsRecvPerSec;
    public long SentTotal, RecvTotal, Errors, Discards;
    public NetworkInterface? Nic;
}

public sealed class GpuSample
{
    public string Key = "";
    public string Name = "";
    public double Util;
    public Dictionary<string, double> Engines = new();
    public double DedicatedUsed, SharedUsed;
    public ulong DedicatedTotal, SharedTotal;
    /// <summary>°C from the display driver; NaN when it reports none (typical for integrated GPUs).</summary>
    public double Temp = double.NaN;
    public DxgiAdapter? Adapter;
}

public sealed class SystemSample
{
    public double[] CoreUtil = [], CoreKernel = [];
    public double CpuTotal, CpuUser, CpuKernel, CpuDpc, CpuInterrupt;
    public double FreqMhz, Utility, CtxSwitches, Syscalls, Interrupts, QueueLength;
    /// <summary>CPU temperature in °C; NaN when the machine has no sensor reachable from user mode.</summary>
    public double CpuTemp = double.NaN;
    /// <summary>Per logical processor: the temperature of its physical core (empty when the source has no cores).</summary>
    public double[] CoreTemp = [];
    public int Processes, Threads, Handles;
    public TimeSpan Uptime;

    public ulong MemTotal, MemAvail, CommitTotal, CommitLimit, CommitPeak, SystemCache, PagedPool, NonPagedPool;
    public double Modified, Standby, FreeZero, PageFaults, PageReads, PagesPerSec, PageFileUsage;
    public long Compressed;

    public List<DiskSample> Disks = [];
    public List<NetSample> Nets = [];
    public List<GpuSample> Gpus = [];
    public Dictionary<int, (double util, long dedicated)> GpuByPid = new();
}

/// <summary>System-wide counters: CPU (per core), memory, physical disks, network adapters and GPUs.</summary>
public sealed partial class SystemCollector : IDisposable
{
    private readonly int _cpuCount = Environment.ProcessorCount;
    private IntPtr _cpuBuf;
    private long[] _prevIdle = [], _prevKernel = [], _prevUser = [], _prevDpc = [], _prevInt = [];
    private bool _hasPrevCpu;

    private readonly PdhQuery _pdh = new();
    private readonly PdhCounter? _perf, _freq, _utility, _ctx, _sys, _intr, _queue;
    private readonly PdhCounter? _modified, _standbyCore, _standbyNormal, _standbyReserve, _freeZero, _pageFaults, _pageReads, _pages, _pageFile;
    private readonly PdhCounter? _diskIdle, _diskRead, _diskWrite, _diskReadOps, _diskWriteOps, _diskResp, _diskQueue;
    private readonly PdhCounter? _gpuEngine, _gpuDedicated, _gpuShared, _gpuProcDedicated;
    private readonly List<DxgiAdapter> _adapters;
    private readonly CpuThermal _thermal = new();
    private readonly GpuThermal _gpuThermal = new();

    private List<NetworkInterface> _nics = [];
    private DateTime _nicsRefreshed = DateTime.MinValue;
    private readonly Dictionary<string, (long sent, long recv, long ps, long pr)> _prevNet = new();
    private long _lastNetTs;

    public SystemCollector()
    {
        _perf = _pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
        _freq = _pdh.Add(@"\Processor Information(_Total)\Processor Frequency");
        _utility = _pdh.Add(@"\Processor Information(_Total)\% Processor Utility");
        _ctx = _pdh.Add(@"\System\Context Switches/sec");
        _sys = _pdh.Add(@"\System\System Calls/sec");
        _intr = _pdh.Add(@"\Processor(_Total)\Interrupts/sec");
        _queue = _pdh.Add(@"\System\Processor Queue Length");

        _modified = _pdh.Add(@"\Memory\Modified Page List Bytes");
        _standbyCore = _pdh.Add(@"\Memory\Standby Cache Core Bytes");
        _standbyNormal = _pdh.Add(@"\Memory\Standby Cache Normal Priority Bytes");
        _standbyReserve = _pdh.Add(@"\Memory\Standby Cache Reserve Bytes");
        _freeZero = _pdh.Add(@"\Memory\Free & Zero Page List Bytes");
        _pageFaults = _pdh.Add(@"\Memory\Page Faults/sec");
        _pageReads = _pdh.Add(@"\Memory\Page Reads/sec");
        _pages = _pdh.Add(@"\Memory\Pages/sec");
        _pageFile = _pdh.Add(@"\Paging File(_Total)\% Usage");

        _diskIdle = _pdh.Add(@"\PhysicalDisk(*)\% Idle Time");
        _diskRead = _pdh.Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
        _diskWrite = _pdh.Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
        _diskReadOps = _pdh.Add(@"\PhysicalDisk(*)\Disk Reads/sec");
        _diskWriteOps = _pdh.Add(@"\PhysicalDisk(*)\Disk Writes/sec");
        _diskResp = _pdh.Add(@"\PhysicalDisk(*)\Avg. Disk sec/Transfer");
        _diskQueue = _pdh.Add(@"\PhysicalDisk(*)\Current Disk Queue Length");

        _gpuEngine = _pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
        _gpuDedicated = _pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _gpuShared = _pdh.Add(@"\GPU Adapter Memory(*)\Shared Usage");
        _gpuProcDedicated = _pdh.Add(@"\GPU Process Memory(*)\Dedicated Usage");

        _adapters = Dxgi.EnumAdapters().Where(a => !a.IsSoftware).GroupBy(a => a.LuidKey).Select(g => g.First()).ToList();
        TempSource = _thermal.Source;
        _pdh.Collect();
        CollectCpu(new SystemSample());
    }

    public static double BaseMhz { get; private set; }

    /// <summary>Where <see cref="SystemSample.CpuTemp"/> comes from; empty when there is no sensor.</summary>
    public static string TempSource { get; private set; } = "";

    public SystemSample Collect()
    {
        var s = new SystemSample { Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64) };
        CollectCpu(s);
        _pdh.Collect();

        double perf = _perf?.Value ?? double.NaN;
        double freq = _freq?.Value ?? double.NaN;
        if (BaseMhz <= 0 && freq > 0) BaseMhz = freq;
        s.FreqMhz = !double.IsNaN(perf) && freq > 0 ? freq * perf / 100.0 : double.NaN;
        s.Utility = _utility?.Value ?? double.NaN;
        s.CtxSwitches = _ctx?.Value ?? double.NaN;
        s.Syscalls = _sys?.Value ?? double.NaN;
        s.Interrupts = _intr?.Value ?? double.NaN;
        s.QueueLength = _queue?.Value ?? double.NaN;
        s.CpuTemp = _thermal.Read(out s.CoreTemp);
        TempSource = _thermal.Source;

        CollectMemory(s);
        CollectDisks(s);
        CollectNet(s);
        CollectGpu(s);
        return s;
    }

    // ───────────────────── CPU ─────────────────────
    private void CollectCpu(SystemSample s)
    {
        const int entry = 48; // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
        int size = entry * _cpuCount;
        if (_cpuBuf == IntPtr.Zero) _cpuBuf = Marshal.AllocHGlobal(size);
        if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, _cpuBuf, size, out int ret) != 0) return;
        int n = ret / entry;
        if (_prevIdle.Length != n)
        {
            _prevIdle = new long[n]; _prevKernel = new long[n]; _prevUser = new long[n]; _prevDpc = new long[n]; _prevInt = new long[n];
            _hasPrevCpu = false;
        }
        s.CoreUtil = new double[n];
        s.CoreKernel = new double[n];
        double sumTotal = 0, sumIdle = 0, sumKernel = 0, sumUser = 0, sumDpc = 0, sumInt = 0;
        for (int i = 0; i < n; i++)
        {
            IntPtr p = _cpuBuf + i * entry;
            long idle = Marshal.ReadInt64(p, 0);
            long kernel = Marshal.ReadInt64(p, 8); // includes idle
            long user = Marshal.ReadInt64(p, 16);
            long dpc = Marshal.ReadInt64(p, 24);
            long intr = Marshal.ReadInt64(p, 32);
            if (_hasPrevCpu)
            {
                double dIdle = idle - _prevIdle[i];
                double dKernel = kernel - _prevKernel[i];
                double dUser = user - _prevUser[i];
                double total = dKernel + dUser;
                if (total > 0)
                {
                    s.CoreUtil[i] = Math.Clamp(100.0 * (total - dIdle) / total, 0, 100);
                    s.CoreKernel[i] = Math.Clamp(100.0 * (dKernel - dIdle) / total, 0, 100);
                }
                sumTotal += total; sumIdle += dIdle; sumKernel += dKernel - dIdle; sumUser += dUser;
                sumDpc += dpc - _prevDpc[i]; sumInt += intr - _prevInt[i];
            }
            _prevIdle[i] = idle; _prevKernel[i] = kernel; _prevUser[i] = user; _prevDpc[i] = dpc; _prevInt[i] = intr;
        }
        if (_hasPrevCpu && sumTotal > 0)
        {
            s.CpuTotal = Math.Clamp(100.0 * (sumTotal - sumIdle) / sumTotal, 0, 100);
            s.CpuKernel = Math.Clamp(100.0 * sumKernel / sumTotal, 0, 100);
            s.CpuUser = Math.Clamp(100.0 * sumUser / sumTotal, 0, 100);
            s.CpuDpc = Math.Clamp(100.0 * sumDpc / sumTotal, 0, 100);
            s.CpuInterrupt = Math.Clamp(100.0 * sumInt / sumTotal, 0, 100);
        }
        _hasPrevCpu = true;
    }

    // ───────────────────── Memory ─────────────────────
    private void CollectMemory(SystemSample s)
    {
        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref ms))
        {
            s.MemTotal = ms.ullTotalPhys;
            s.MemAvail = ms.ullAvailPhys;
        }
        if (GetPerformanceInfo(out var pi, Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
        {
            ulong page = (ulong)pi.PageSize;
            s.CommitTotal = (ulong)pi.CommitTotal * page;
            s.CommitLimit = (ulong)pi.CommitLimit * page;
            s.CommitPeak = (ulong)pi.CommitPeak * page;
            s.SystemCache = (ulong)pi.SystemCache * page;
            s.PagedPool = (ulong)pi.KernelPaged * page;
            s.NonPagedPool = (ulong)pi.KernelNonpaged * page;
            s.Processes = (int)pi.ProcessCount;
            s.Threads = (int)pi.ThreadCount;
            s.Handles = (int)pi.HandleCount;
        }
        s.Modified = _modified?.Value ?? double.NaN;
        s.Standby = (_standbyCore?.Value ?? 0) + (_standbyNormal?.Value ?? 0) + (_standbyReserve?.Value ?? 0);
        s.FreeZero = _freeZero?.Value ?? double.NaN;
        s.PageFaults = _pageFaults?.Value ?? double.NaN;
        s.PageReads = _pageReads?.Value ?? double.NaN;
        s.PagesPerSec = _pages?.Value ?? double.NaN;
        s.PageFileUsage = _pageFile?.Value ?? double.NaN;
    }

    // ───────────────────── Disks ─────────────────────
    private void CollectDisks(SystemSample s)
    {
        if (_diskIdle == null) return;
        var map = new Dictionary<string, DiskSample>();
        DiskSample Get(string inst)
        {
            if (!map.TryGetValue(inst, out var d))
            {
                d = new DiskSample { Instance = inst };
                var parts = inst.Split(' ', 2);
                d.Number = int.TryParse(parts[0], out var num) ? num : -1;
                d.Letters = parts.Length > 1 ? parts[1] : "";
                map[inst] = d;
            }
            return d;
        }
        void Fill(PdhCounter? c, Action<DiskSample, double> set)
        {
            if (c == null) return;
            foreach (var kv in c.Values)
                if (kv.Key != "_Total") set(Get(kv.Key), kv.Value);
        }
        Fill(_diskIdle, (d, v) => d.Active = Math.Clamp(100 - v, 0, 100));
        Fill(_diskRead, (d, v) => d.ReadBps = v);
        Fill(_diskWrite, (d, v) => d.WriteBps = v);
        Fill(_diskReadOps, (d, v) => d.ReadIops = v);
        Fill(_diskWriteOps, (d, v) => d.WriteIops = v);
        Fill(_diskResp, (d, v) => d.ResponseMs = v * 1000);
        Fill(_diskQueue, (d, v) => d.Queue = v);
        s.Disks = map.Values.Where(d => d.Number >= 0).OrderBy(d => d.Number).ToList();
    }

    // ───────────────────── Network ─────────────────────
    private void CollectNet(SystemSample s)
    {
        if ((DateTime.UtcNow - _nicsRefreshed).TotalSeconds > 10)
        {
            try
            {
                _nics = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                                && n.OperationalStatus == OperationalStatus.Up)
                    .ToList();
            }
            catch { _nics = []; }
            _nicsRefreshed = DateTime.UtcNow;
        }
        long now = Stopwatch.GetTimestamp();
        double dt = _lastNetTs == 0 ? 0 : (now - _lastNetTs) / (double)Stopwatch.Frequency;
        _lastNetTs = now;
        foreach (var nic in _nics)
        {
            try
            {
                var st = nic.GetIPStatistics();
                var ns = new NetSample
                {
                    Id = nic.Id, Name = nic.Name, Description = nic.Description, Type = nic.NetworkInterfaceType,
                    Speed = nic.Speed, Nic = nic,
                    SentTotal = st.BytesSent, RecvTotal = st.BytesReceived,
                    Errors = st.IncomingPacketsWithErrors + st.OutgoingPacketsWithErrors,
                    Discards = st.IncomingPacketsDiscarded + st.OutgoingPacketsDiscarded,
                };
                long ps = st.UnicastPacketsSent + st.NonUnicastPacketsSent;
                long pr = st.UnicastPacketsReceived + st.NonUnicastPacketsReceived;
                if (dt > 0 && _prevNet.TryGetValue(nic.Id, out var prev))
                {
                    ns.SendBps = Math.Max(0, (ns.SentTotal - prev.sent) / dt);
                    ns.RecvBps = Math.Max(0, (ns.RecvTotal - prev.recv) / dt);
                    ns.PacketsSentPerSec = Math.Max(0, (ps - prev.ps) / dt);
                    ns.PacketsRecvPerSec = Math.Max(0, (pr - prev.pr) / dt);
                }
                _prevNet[nic.Id] = (ns.SentTotal, ns.RecvTotal, ps, pr);
                s.Nets.Add(ns);
            }
            catch { /* adapter vanished */ }
        }
    }

    // ───────────────────── GPU ─────────────────────
    [GeneratedRegex(@"pid_(\d+)_(luid_0x[0-9a-f]+_0x[0-9a-f]+)_phys_(\d+)_eng_(\d+)_engtype_(.*)", RegexOptions.IgnoreCase)]
    private static partial Regex EngineRx();

    [GeneratedRegex(@"(luid_0x[0-9a-f]+_0x[0-9a-f]+)_phys_(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AdapterRx();

    [GeneratedRegex(@"pid_(\d+)_", RegexOptions.IgnoreCase)]
    private static partial Regex PidRx();

    private void CollectGpu(SystemSample s)
    {
        if (_gpuEngine == null) return;
        var gpus = new Dictionary<string, GpuSample>();
        GpuSample Get(string luid)
        {
            luid = luid.ToLowerInvariant();
            if (!gpus.TryGetValue(luid, out var g))
            {
                var ad = _adapters.FirstOrDefault(a => a.LuidKey == luid);
                g = new GpuSample
                {
                    Key = luid, Adapter = ad, Name = ad?.Name ?? luid,
                    DedicatedTotal = ad?.DedicatedVideoMemory ?? 0, SharedTotal = ad?.SharedSystemMemory ?? 0
                };
                gpus[luid] = g;
            }
            return g;
        }
        // Pre-create known adapters so idle GPUs still show up.
        foreach (var a in _adapters) Get(a.LuidKey);

        // Sum per physical engine (across processes), then take max per engine type.
        var engineSum = new Dictionary<(string luid, string eng, string type), double>();
        foreach (var kv in _gpuEngine.Values)
        {
            var m = EngineRx().Match(kv.Key);
            if (!m.Success) continue;
            int pid = int.Parse(m.Groups[1].Value);
            string luid = m.Groups[2].Value.ToLowerInvariant();
            string type = m.Groups[5].Value;
            if (string.IsNullOrWhiteSpace(type)) type = "Engine " + m.Groups[4].Value;
            var key = (luid, m.Groups[3].Value + "_" + m.Groups[4].Value, type);
            engineSum[key] = engineSum.GetValueOrDefault(key) + kv.Value;
            if (pid > 0)
            {
                var cur = s.GpuByPid.GetValueOrDefault(pid);
                s.GpuByPid[pid] = (Math.Max(cur.util, kv.Value), cur.dedicated);
            }
        }
        foreach (var kv in engineSum)
        {
            var g = Get(kv.Key.luid);
            double v = Math.Min(100, kv.Value);
            g.Engines[kv.Key.type] = Math.Max(g.Engines.GetValueOrDefault(kv.Key.type), v);
            g.Util = Math.Max(g.Util, v);
        }
        if (_gpuDedicated != null)
            foreach (var kv in _gpuDedicated.Values)
            {
                var m = AdapterRx().Match(kv.Key);
                if (m.Success) Get(m.Groups[1].Value).DedicatedUsed += kv.Value;
            }
        if (_gpuShared != null)
            foreach (var kv in _gpuShared.Values)
            {
                var m = AdapterRx().Match(kv.Key);
                if (m.Success) Get(m.Groups[1].Value).SharedUsed += kv.Value;
            }
        if (_gpuProcDedicated != null)
            foreach (var kv in _gpuProcDedicated.Values)
            {
                var m = PidRx().Match(kv.Key);
                if (!m.Success) continue;
                int pid = int.Parse(m.Groups[1].Value);
                var cur = s.GpuByPid.GetValueOrDefault(pid);
                s.GpuByPid[pid] = (cur.util, cur.dedicated + (long)kv.Value);
            }
        s.Gpus = gpus.Values.Where(g => g.Adapter != null || g.Util > 0 || g.DedicatedUsed > 0).ToList();
        foreach (var g in s.Gpus)
            if (g.Adapter != null) g.Temp = _gpuThermal.Read(g.Adapter);
    }

    public void Dispose()
    {
        _pdh.Dispose();
        _thermal.Dispose();
        _gpuThermal.Dispose();
        if (_cpuBuf != IntPtr.Zero) { Marshal.FreeHGlobal(_cpuBuf); _cpuBuf = IntPtr.Zero; }
    }
}
