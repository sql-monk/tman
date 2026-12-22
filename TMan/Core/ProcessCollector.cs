using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
#if !TMAN_CONSOLE
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
#endif
using static TMan.Native.NativeMethods;

namespace TMan.Core;

public readonly record struct ProcKey(int Pid, long CreateTime);

/// <summary>Process info that does not change during its lifetime; fetched once.</summary>
public sealed class ProcessStatic
{
    public string? Path;
    public string? CommandLine;
    public string? User;
    public string? Description;
    public string? Company;
    public string? Version;
    public string? Integrity;
    public bool? Elevated;
    public string Arch = "";
#if !TMAN_CONSOLE
    public volatile ImageSource? Icon; // set later by the icon worker, see ProcessCollector.IconsLoaded
#endif
    public bool IsWindowsComponent;
    internal IntPtr Handle;
}

public sealed record WindowInfo(IntPtr Hwnd, string Title, bool Hung, int Count);

public sealed class ProcSample
{
    public ProcKey Key;
    public int Pid, ParentPid, Threads, Handles, SessionId, BasePriority;
    public string Name = "";
    public double Cpu, CpuTimeSec;
    public long WorkingSet, PeakWorkingSet, PrivateWs, PrivateBytes, PeakPrivateBytes, VirtualSize, PagedPool, NonPagedPool;
    public long PageFaults;
    public double PageFaultsPerSec, HardFaultsPerSec;
    public uint Gdi, UserObjects;
    public double IoReadPerSec, IoWritePerSec, IoOtherPerSec;
    public long IoReadTotal, IoWriteTotal, IoOtherTotal;
    public double CtxSwitchesPerSec;
    public bool Suspended;
    public double Gpu;
    public long GpuDedicated;
    public DateTime StartTime;
    public ProcessStatic Static = null!;
    public WindowInfo? Window;
}

public sealed class ProcessSnapshot
{
    public List<ProcSample> Items = [];
    public int ThreadCount, HandleCount;
    public long CompressedBytes;
}

/// <summary>
/// Enumerates processes with a single NtQuerySystemInformation call (the same data Task Manager uses,
/// without opening every process on every tick).
/// </summary>
public sealed class ProcessCollector : IDisposable
{
    private struct Prev
    {
        public long CpuTime, ReadBytes, WriteBytes, OtherBytes, PageFaults, HardFaults, CtxSwitches;
    }

    private IntPtr _buf;
    private int _bufSize = 2 * 1024 * 1024;
    private Dictionary<ProcKey, Prev> _prev = new();
    private readonly Dictionary<ProcKey, ProcessStatic> _static = new();
    private readonly Dictionary<string, string> _userCache = new();
    private readonly Dictionary<string, (string? desc, string? company, string? ver)> _versionCache = new(StringComparer.OrdinalIgnoreCase);
#if !TMAN_CONSOLE
    private readonly Dictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private List<ProcessStatic> _iconQueue = [];
    private Task _iconWorker = Task.CompletedTask;

    /// <summary>More <see cref="ProcessStatic.Icon"/> values are available. Raised on a worker thread.</summary>
    public event Action? IconsLoaded;
#endif
    private readonly int _cpuCount = Environment.ProcessorCount;
    private readonly string _windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    private long _lastTimestamp;

    public ProcessSnapshot Collect(Dictionary<int, (double util, long dedicated)>? gpu)
    {
        var snap = new ProcessSnapshot();
        if (!Query()) return snap;

        long now = Stopwatch.GetTimestamp();
        double elapsedSec = _lastTimestamp == 0 ? 0 : (now - _lastTimestamp) / (double)Stopwatch.Frequency;
        double elapsed100ns = elapsedSec * 1e7;
        _lastTimestamp = now;

        var windows = ScanWindows();
        var next = new Dictionary<ProcKey, Prev>(_prev.Count + 16);
        IntPtr p = _buf;
        while (true)
        {
            int nextOffset = Marshal.ReadInt32(p, 0);
            int threads = Marshal.ReadInt32(p, 4);
            long pid64 = Marshal.ReadInt64(p, 80);
            int pid = (int)pid64;

            if (pid != 0)
            {
                var s = new ProcSample
                {
                    Pid = pid,
                    Threads = threads,
                    PrivateWs = Marshal.ReadInt64(p, 8),
                    ParentPid = (int)Marshal.ReadInt64(p, 88),
                    Handles = Marshal.ReadInt32(p, 96),
                    SessionId = Marshal.ReadInt32(p, 100),
                    BasePriority = Marshal.ReadInt32(p, 72),
                    VirtualSize = Marshal.ReadInt64(p, 120),
                    PeakWorkingSet = Marshal.ReadInt64(p, 136),
                    WorkingSet = Marshal.ReadInt64(p, 144),
                    PagedPool = Marshal.ReadInt64(p, 160),
                    NonPagedPool = Marshal.ReadInt64(p, 176),
                    PrivateBytes = Marshal.ReadInt64(p, 184),
                    PeakPrivateBytes = Marshal.ReadInt64(p, 192),
                };
                long createTime = Marshal.ReadInt64(p, 32);
                long cpuTime = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
                long hardFaults = (uint)Marshal.ReadInt32(p, 16);
                long pageFaults = (uint)Marshal.ReadInt32(p, 128);
                long readBytes = Marshal.ReadInt64(p, 232);
                long writeBytes = Marshal.ReadInt64(p, 240);
                long otherBytes = Marshal.ReadInt64(p, 248);
                s.Name = ReadUnicodeString(p + 56) ?? (pid == 4 ? "System" : "?");

                // Threads follow the process entry (SYSTEM_THREAD_INFORMATION, 0x50 bytes each).
                long ctx = 0;
                bool allSuspended = threads > 0;
                for (int t = 0; t < threads; t++)
                {
                    IntPtr tp = p + 256 + t * 80;
                    ctx += (uint)Marshal.ReadInt32(tp, 64);
                    int state = Marshal.ReadInt32(tp, 68);
                    int waitReason = Marshal.ReadInt32(tp, 72);
                    if (state != 5 || waitReason != 5) allSuspended = false;
                }

                s.Key = new ProcKey(pid, createTime);
                s.CpuTimeSec = cpuTime / 1e7;
                s.PageFaults = pageFaults;
                s.IoReadTotal = readBytes;
                s.IoWriteTotal = writeBytes;
                s.IoOtherTotal = otherBytes;
                s.Suspended = allSuspended && pid != 4;
                s.StartTime = createTime > 0 ? DateTime.FromFileTime(createTime) : DateTime.MinValue;

                if (elapsedSec > 0 && _prev.TryGetValue(s.Key, out var pr))
                {
                    s.Cpu = Math.Clamp((cpuTime - pr.CpuTime) / (elapsed100ns * _cpuCount) * 100.0, 0, 100);
                    s.IoReadPerSec = Math.Max(0, (readBytes - pr.ReadBytes) / elapsedSec);
                    s.IoWritePerSec = Math.Max(0, (writeBytes - pr.WriteBytes) / elapsedSec);
                    s.IoOtherPerSec = Math.Max(0, (otherBytes - pr.OtherBytes) / elapsedSec);
                    s.PageFaultsPerSec = Math.Max(0, (pageFaults - pr.PageFaults) / elapsedSec);
                    s.HardFaultsPerSec = Math.Max(0, (hardFaults - pr.HardFaults) / elapsedSec);
                    s.CtxSwitchesPerSec = Math.Max(0, (ctx - pr.CtxSwitches) / elapsedSec);
                }
                next[s.Key] = new Prev
                {
                    CpuTime = cpuTime, ReadBytes = readBytes, WriteBytes = writeBytes, OtherBytes = otherBytes,
                    PageFaults = pageFaults, HardFaults = hardFaults, CtxSwitches = ctx
                };

                if (!_static.TryGetValue(s.Key, out var st))
                {
                    st = LoadStatic(pid, s.Name, s.SessionId);
                    _static[s.Key] = st;
                }
                s.Static = st;

                if (st.Handle != IntPtr.Zero && s.SessionId != 0)
                {
                    s.Gdi = GetGuiResources(st.Handle, GR_GDIOBJECTS);
                    s.UserObjects = GetGuiResources(st.Handle, GR_USEROBJECTS);
                }
                if (gpu != null && gpu.TryGetValue(pid, out var g))
                {
                    s.Gpu = g.util;
                    s.GpuDedicated = g.dedicated;
                }
                windows.TryGetValue(pid, out s.Window);

                if (pid > 4 && s.Name.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase))
                    snap.CompressedBytes = s.WorkingSet;

                snap.ThreadCount += threads;
                snap.HandleCount += s.Handles;
                snap.Items.Add(s);
            }
            else
            {
                snap.ThreadCount += threads;
            }

            if (nextOffset == 0) break;
            p += nextOffset;
        }

        // Drop info about exited processes.
        foreach (var key in _static.Keys.Where(k => !next.ContainsKey(k)).ToList())
        {
            var st = _static[key];
            if (st.Handle != IntPtr.Zero) CloseHandle(st.Handle);
            _static.Remove(key);
        }
        _prev = next;
#if !TMAN_CONSOLE
        LoadPendingIcons();
#endif
        return snap;
    }

    private bool Query()
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (_buf == IntPtr.Zero) _buf = Marshal.AllocHGlobal(_bufSize);
            int st = NtQuerySystemInformation(SystemProcessInformation, _buf, _bufSize, out int needed);
            if (st == 0) return true;
            if (st == STATUS_INFO_LENGTH_MISMATCH || st == STATUS_BUFFER_TOO_SMALL)
            {
                Marshal.FreeHGlobal(_buf);
                _buf = IntPtr.Zero;
                _bufSize = Math.Max(_bufSize * 2, needed + 256 * 1024);
                continue;
            }
            return false;
        }
        return false;
    }

#if !TMAN_CONSOLE
    /// <summary>
    /// Icons come from the shell, which takes several ms per file and serializes parallel calls: hundreds of files
    /// would hold the first list back for about a second. So they load on a worker after the list is out.
    /// </summary>
    private void LoadPendingIcons()
    {
        if (_iconQueue.Count == 0) return;
        var batch = _iconQueue;
        _iconQueue = [];
        _iconWorker = _iconWorker.ContinueWith(_ => // one batch at a time: only the worker touches _iconCache
        {
            int loaded = 0;
            foreach (var st in batch)
            {
                if (!_iconCache.TryGetValue(st.Path!, out var icon))
                {
                    icon = LoadIcon(st.Path!);
                    _iconCache[st.Path!] = icon;
                    if (++loaded % 30 == 0) IconsLoaded?.Invoke();
                }
                st.Icon = icon;
            }
            IconsLoaded?.Invoke();
        }, TaskScheduler.Default);
    }
#endif

    private static (string? desc, string? company, string? ver) LoadVersion(string path)
    {
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(path);
            return (Clean(fvi.FileDescription), Clean(fvi.CompanyName), Clean(fvi.FileVersion));
        }
        catch { return (null, null, null); }
    }

    private ProcessStatic LoadStatic(int pid, string name, int session)
    {
        var st = new ProcessStatic();
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        st.Handle = h;
        if (h != IntPtr.Zero)
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (QueryFullProcessImageNameW(h, 0, sb, ref size)) st.Path = sb.ToString(0, size);
            st.CommandLine = ReadCommandLine(h);
            ReadToken(h, st);
            if (IsWow64Process2(h, out ushort pm, out ushort nm))
            {
                st.Arch = pm switch
                {
                    0 => nm == 0xAA64 ? "ARM64" : "x64",
                    0x14c => "x86 (32-біт)",
                    0x1c4 => "ARM (32-біт)",
                    _ => $"0x{pm:X}"
                };
            }
        }
        // Without access to the process (services, other users) the kernel still tells us the image path.
        if (st.Path == null && pid > 4 && ImagePathById(pid) is { } nt) st.Path = NtPathToDos(nt);

        if (pid == 4 || name is "Registry" or "Secure System" or "Memory Compression" or "smss.exe" or "csrss.exe" or "wininit.exe" or "services.exe" or "lsass.exe")
            st.IsWindowsComponent = true;
        if (st.Path != null)
        {
            if (st.Path.StartsWith(_windir, StringComparison.OrdinalIgnoreCase)) st.IsWindowsComponent = true;
            if (!_versionCache.TryGetValue(st.Path, out var vi))
            {
                vi = LoadVersion(st.Path);
                _versionCache[st.Path] = vi;
            }
            (st.Description, st.Company, st.Version) = vi;
#if !TMAN_CONSOLE
            _iconQueue.Add(st);
#endif
        }
        else if (session == 0 && pid <= 1000 && st.User is null or "NT AUTHORITY\\SYSTEM")
        {
            st.IsWindowsComponent |= st.CommandLine == null;
        }
        return st;
    }

    private Dictionary<string, string>? _devMap;

    private string? NtPathToDos(string nt)
    {
        if (_devMap == null)
        {
            _devMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder(1024);
            for (char c = 'A'; c <= 'Z'; c++)
            {
                sb.Clear();
                if (QueryDosDeviceW($"{c}:", sb, sb.Capacity) > 0) _devMap.TryAdd(sb.ToString(), $"{c}:");
            }
        }
        foreach (var (dev, letter) in _devMap)
            if (nt.StartsWith(dev + "\\", StringComparison.OrdinalIgnoreCase))
                return letter + nt[dev.Length..];
        if (nt.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) return _windir + nt[12..];
        if (nt.StartsWith(@"\??\")) return nt[4..];
        return null;
    }

    /// <summary>SystemProcessIdInformation: full NT image path for any PID, no process handle needed.</summary>
    internal static string? ImagePathById(int pid)
    {
        int cap = 1024;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal(cap);
            IntPtr info = Marshal.AllocHGlobal(24); // HANDLE ProcessId; UNICODE_STRING ImageName
            try
            {
                Marshal.WriteInt64(info, 0, pid);
                Marshal.WriteInt16(info, 8, 0);
                Marshal.WriteInt16(info, 10, unchecked((short)cap));
                Marshal.WriteInt32(info, 12, 0);
                Marshal.WriteIntPtr(info, 16, buf);
                int st = NtQuerySystemInformation(SystemProcessIdInformation, info, 24, out _);
                if (st == 0)
                {
                    int len = (ushort)Marshal.ReadInt16(info, 8);
                    return len > 0 ? Marshal.PtrToStringUni(buf, len / 2) : null;
                }
                if (st != STATUS_INFO_LENGTH_MISMATCH) return null;
                cap = (ushort)Marshal.ReadInt16(info, 10);
                if (cap <= 0) return null;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
                Marshal.FreeHGlobal(info);
            }
        }
        return null;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? ReadCommandLine(IntPtr h)
    {
        int st = NtQueryInformationProcess(h, ProcessCommandLineInformation, IntPtr.Zero, 0, out int len);
        if (len <= 0 || len > 1 << 20) return null;
        IntPtr buf = Marshal.AllocHGlobal(len);
        try
        {
            st = NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, len, out _);
            return st == 0 ? ReadUnicodeString(buf) : null;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private void ReadToken(IntPtr h, ProcessStatic st)
    {
        if (!OpenProcessToken(h, TOKEN_QUERY, out IntPtr token)) return;
        IntPtr buf = Marshal.AllocHGlobal(512);
        try
        {
            if (GetTokenInformation(token, TokenUser, buf, 512, out _))
            {
                var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buf));
                string key = sid.Value;
                if (!_userCache.TryGetValue(key, out var user))
                {
                    try { user = sid.Translate(typeof(NTAccount)).Value; }
                    catch { user = key; }
                    _userCache[key] = user;
                }
                st.User = user;
            }
            if (GetTokenInformation(token, TokenElevation, buf, 512, out _))
                st.Elevated = Marshal.ReadInt32(buf) != 0;
            if (GetTokenInformation(token, TokenIntegrityLevel, buf, 512, out _))
            {
                var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buf));
                string v = sid.Value;
                int rid = int.TryParse(v[(v.LastIndexOf('-') + 1)..], out var r) ? r : -1;
                st.Integrity = rid switch
                {
                    0 => "Ненадійний",
                    < 0x2000 => "Низький",
                    < 0x3000 => "Середній",
                    < 0x4000 => "Високий",
                    < 0x5000 => "Системний",
                    _ => "Захищений"
                };
            }
        }
        catch { /* ignore */ }
        finally
        {
            Marshal.FreeHGlobal(buf);
            CloseHandle(token);
        }
    }

#if !TMAN_CONSOLE
    internal static ImageSource? LoadIcon(string path)
    {
        try
        {
            var info = new SHFILEINFO();
            IntPtr r = SHGetFileInfoW(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_SMALLICON);
            if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var wb = new WriteableBitmap(src);
                wb.Freeze();
                return wb;
            }
            finally { DestroyIcon(info.hIcon); }
        }
        catch { return null; }
    }
#endif

    private static Dictionary<int, WindowInfo> ScanWindows()
    {
        var result = new Dictionary<int, WindowInfo>();
        var sb = new StringBuilder(256);
        EnumWindowsProc cb = (hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero) return true;
            if ((GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return true;
            if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
            sb.Clear();
            int len = InternalGetWindowText(hWnd, sb, sb.Capacity);
            if (len <= 0) return true;
            GetWindowThreadProcessId(hWnd, out int pid);
            bool hung = IsHungAppWindow(hWnd);
            if (result.TryGetValue(pid, out var existing))
                result[pid] = existing with { Hung = existing.Hung || hung, Count = existing.Count + 1 };
            else
                result[pid] = new WindowInfo(hWnd, sb.ToString(), hung, 1);
            return true;
        };
        EnumWindows(cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return result;
    }

    public void Dispose()
    {
        foreach (var st in _static.Values)
            if (st.Handle != IntPtr.Zero) CloseHandle(st.Handle);
        _static.Clear();
        if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; }
    }
}
