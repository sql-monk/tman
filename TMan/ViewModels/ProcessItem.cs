using System.Windows.Media;
using TMan.Controls;
using TMan.Core;

namespace TMan.ViewModels;

public sealed class ProcessItem : ObservableObject
{
    private const int HistoryLen = 600;

    private double _cpu, _cpuTime, _pageFaultsPerSec, _hardFaultsPerSec, _ioRead, _ioWrite, _ioOther, _ctxSwitches, _gpu;
    private long _privateWs, _workingSet, _peakWs, _privateBytes, _peakPrivate, _virtual, _paged, _nonPaged, _pageFaults, _ioReadTotal, _ioWriteTotal, _gpuDedicated;
    private int _threads, _handles, _basePriority, _depth, _treeOrder, _childCount;
    private uint _gdi, _userObj;
    private string _status = "", _windowTitle = "", _services = "", _parentName = "";
    private string _kind = "";
    private readonly ProcessStatic _static;
    private ImageSource? _icon;

    public ProcessItem(ProcSample s)
    {
        Key = s.Key;
        Pid = s.Pid;
        ParentPid = s.ParentPid;
        Name = s.Name;
        SessionId = s.SessionId;
        StartTime = s.StartTime;
        var st = s.Static;
        Path = st.Path;
        CommandLine = st.CommandLine;
        User = st.User;
        Description = st.Description ?? Name;
        Company = st.Company;
        Version = st.Version;
        Arch = st.Arch;
        Integrity = st.Integrity;
        Elevated = st.Elevated switch { true => "Так", false => "Ні", _ => "—" };
        _static = st;
        Icon = st.Icon;
        IsWindowsComponent = st.IsWindowsComponent;
        SearchText = string.Join('\n', Name, Pid.ToString(), Path, CommandLine, User, Description, Company).ToLowerInvariant();

        CpuSeries = new ChartSeries(Palette.Cpu, capacity: HistoryLen);
        MemSeries = new ChartSeries(Palette.Memory, capacity: HistoryLen);
        IoReadSeries = new ChartSeries(Palette.Disk, capacity: HistoryLen);
        IoWriteSeries = new ChartSeries(Palette.DiskWrite, fill: false, capacity: HistoryLen);
        CpuChart = [CpuSeries];
        MemChart = [MemSeries];
        IoChart = [IoReadSeries, IoWriteSeries];
    }

    public ProcKey Key { get; }
    public int Pid { get; }
    public int ParentPid { get; }
    public string Name { get; }
    public int SessionId { get; }
    public DateTime StartTime { get; }
    public string? Path { get; }
    public string? CommandLine { get; }
    public string? User { get; }
    public string Description { get; }
    public string? Company { get; }
    public string? Version { get; }
    public string Arch { get; }
    public string? Integrity { get; }
    public string Elevated { get; }
    public ImageSource? Icon { get => _icon; private set => Set(ref _icon, value); }
    /// <summary>Picks up the icon once the collector has loaded it.</summary>
    internal void RefreshIcon() => Icon = _static.Icon;
    public bool IsWindowsComponent { get; }
    internal string SearchText { get; }
    public IntPtr MainWindow { get; private set; }

    public ChartSeries CpuSeries { get; }
    public ChartSeries MemSeries { get; }
    public ChartSeries IoReadSeries { get; }
    public ChartSeries IoWriteSeries { get; }
    public ChartSeries[] CpuChart { get; }
    public ChartSeries[] MemChart { get; }
    public ChartSeries[] IoChart { get; }

    public double Cpu { get => _cpu; private set => Set(ref _cpu, value); }
    public double CpuTime { get => _cpuTime; private set => Set(ref _cpuTime, value); }
    public long PrivateWs { get => _privateWs; private set => Set(ref _privateWs, value); }
    public long WorkingSet { get => _workingSet; private set => Set(ref _workingSet, value); }
    public long PeakWorkingSet { get => _peakWs; private set => Set(ref _peakWs, value); }
    public long PrivateBytes { get => _privateBytes; private set => Set(ref _privateBytes, value); }
    public long PeakPrivateBytes { get => _peakPrivate; private set => Set(ref _peakPrivate, value); }
    public long VirtualSize { get => _virtual; private set => Set(ref _virtual, value); }
    public long PagedPool { get => _paged; private set => Set(ref _paged, value); }
    public long NonPagedPool { get => _nonPaged; private set => Set(ref _nonPaged, value); }
    public long PageFaults { get => _pageFaults; private set => Set(ref _pageFaults, value); }
    public double PageFaultsPerSec { get => _pageFaultsPerSec; private set => Set(ref _pageFaultsPerSec, value); }
    public double HardFaultsPerSec { get => _hardFaultsPerSec; private set => Set(ref _hardFaultsPerSec, value); }
    public int Threads { get => _threads; private set => Set(ref _threads, value); }
    public int Handles { get => _handles; private set => Set(ref _handles, value); }
    public uint GdiObjects { get => _gdi; private set => Set(ref _gdi, value); }
    public uint UserObjects { get => _userObj; private set => Set(ref _userObj, value); }
    public double IoReadPerSec { get => _ioRead; private set => Set(ref _ioRead, value); }
    public double IoWritePerSec { get => _ioWrite; private set => Set(ref _ioWrite, value); }
    public double IoOtherPerSec { get => _ioOther; private set => Set(ref _ioOther, value); }
    public long IoReadTotal { get => _ioReadTotal; private set => Set(ref _ioReadTotal, value); }
    public long IoWriteTotal { get => _ioWriteTotal; private set => Set(ref _ioWriteTotal, value); }
    public double CtxSwitchesPerSec { get => _ctxSwitches; private set => Set(ref _ctxSwitches, value); }
    public double Gpu { get => _gpu; private set => Set(ref _gpu, value); }
    public long GpuDedicated { get => _gpuDedicated; private set => Set(ref _gpuDedicated, value); }
    public int BasePriority { get => _basePriority; private set { if (Set(ref _basePriority, value)) Raise(nameof(Priority)); } }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string WindowTitle { get => _windowTitle; private set => Set(ref _windowTitle, value); }
    public string Kind { get => _kind; private set => Set(ref _kind, value); }
    public string Services { get => _services; set => Set(ref _services, value); }
    public string ParentName { get => _parentName; set => Set(ref _parentName, value); }
    public int Depth { get => _depth; set => Set(ref _depth, value); }
    public int TreeOrder { get => _treeOrder; set => Set(ref _treeOrder, value); }
    public int ChildCount { get => _childCount; set => Set(ref _childCount, value); }

    public string Priority => BasePriority switch
    {
        <= 0 => "—",
        <= 4 => "Низький",
        <= 6 => "Нижче звичайного",
        <= 8 => "Звичайний",
        <= 10 => "Вище звичайного",
        <= 15 => "Високий",
        _ => "Реального часу"
    };

    public void Update(ProcSample s)
    {
        Cpu = Math.Round(s.Cpu, 2);
        CpuTime = Math.Floor(s.CpuTimeSec);
        PrivateWs = s.PrivateWs;
        WorkingSet = s.WorkingSet;
        PeakWorkingSet = s.PeakWorkingSet;
        PrivateBytes = s.PrivateBytes;
        PeakPrivateBytes = s.PeakPrivateBytes;
        VirtualSize = s.VirtualSize;
        PagedPool = s.PagedPool;
        NonPagedPool = s.NonPagedPool;
        PageFaults = s.PageFaults;
        PageFaultsPerSec = Math.Round(s.PageFaultsPerSec);
        HardFaultsPerSec = Math.Round(s.HardFaultsPerSec);
        Threads = s.Threads;
        Handles = s.Handles;
        GdiObjects = s.Gdi;
        UserObjects = s.UserObjects;
        IoReadPerSec = Math.Round(s.IoReadPerSec);
        IoWritePerSec = Math.Round(s.IoWritePerSec);
        IoOtherPerSec = Math.Round(s.IoOtherPerSec);
        IoReadTotal = s.IoReadTotal;
        IoWriteTotal = s.IoWriteTotal;
        CtxSwitchesPerSec = Math.Round(s.CtxSwitchesPerSec);
        Gpu = Math.Round(s.Gpu, 1);
        GpuDedicated = s.GpuDedicated;
        BasePriority = s.BasePriority;
        MainWindow = s.Window?.Hwnd ?? IntPtr.Zero;
        WindowTitle = s.Window?.Title ?? "";
        Status = s.Suspended ? "Призупинено" : s.Window?.Hung == true ? "Не відповідає" : "";
        Kind = s.Window != null && SessionId != 0 ? "Програма" : IsWindowsComponent ? "Windows" : "Фоновий";

        CpuSeries.Add(s.Cpu);
        MemSeries.Add(s.PrivateWs);
        IoReadSeries.Add(s.IoReadPerSec);
        IoWriteSeries.Add(s.IoWritePerSec);
    }
}

public static class Palette
{
    public static readonly Color Cpu = Color.FromRgb(0x3A, 0x96, 0xDD);
    public static readonly Color CpuKernel = Color.FromRgb(0x1F, 0x5F, 0x9E);
    public static readonly Color Memory = Color.FromRgb(0xA8, 0x6A, 0xDB);
    public static readonly Color Commit = Color.FromRgb(0xD3, 0x6B, 0xA8);
    public static readonly Color Disk = Color.FromRgb(0x5D, 0xB8, 0x4E);
    public static readonly Color DiskWrite = Color.FromRgb(0x2E, 0x7D, 0x32);
    public static readonly Color NetRecv = Color.FromRgb(0xE0, 0x95, 0x4C);
    public static readonly Color NetSend = Color.FromRgb(0xC2, 0x4E, 0x3A);
    public static readonly Color Gpu = Color.FromRgb(0x2F, 0xB5, 0xA5);
    public static readonly Color Freq = Color.FromRgb(0xE8, 0xB9, 0x3A);
    public static readonly Color Temp = Color.FromRgb(0xE8, 0x6A, 0x3A);
}
