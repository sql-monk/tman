using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using TMan.Controls;
using TMan.Core;

namespace TMan.ViewModels;

public abstract class PerfSection : ObservableObject
{
    private string _title, _subtitle = "", _subtitle2 = "", _headerRight = "";

    protected PerfSection(string key, string title, Color accent)
    {
        Key = key;
        _title = title;
        Accent = accent;
    }

    public string Key { get; }
    public Color Accent { get; }
    public string Title { get => _title; protected set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; protected set => Set(ref _subtitle, value); }
    public string Subtitle2 { get => _subtitle2; protected set => Set(ref _subtitle2, value); }
    /// <summary>Device name shown at the top-right of the details page.</summary>
    public string HeaderRight { get => _headerRight; protected set => Set(ref _headerRight, value); }

    public abstract ChartSeries[] Mini { get; }
    public virtual double MiniMax => 100;

    public ObservableCollection<StatItem> Live { get; } = [];
    public ObservableCollection<StatItem> Info { get; } = [];

    protected StatItem L(string label, bool big = false)
    {
        var s = new StatItem(label, big);
        Live.Add(s);
        return s;
    }

    protected void SetInfo(params (string label, string value)[] items)
    {
        Info.Clear();
        foreach (var (label, value) in items)
            if (!string.IsNullOrWhiteSpace(value)) Info.Add(new StatItem(label) { Value = value });
    }

    public virtual void ApplyStatic() { }
}

// ───────────────────────────── CPU ─────────────────────────────
public sealed class CoreVM : ObservableObject
{
    private string _value = "";

    public CoreVM(string label)
    {
        Label = label;
        Chart = [Util, Kernel];
    }

    public string Label { get; }
    public ChartSeries Util { get; } = new(Palette.Cpu);
    public ChartSeries Kernel { get; } = new(Palette.CpuKernel, thickness: 0.8);
    public ChartSeries[] Chart { get; }
    public string Value { get => _value; set => Set(ref _value, value); }
}

public sealed class CpuSection : PerfSection
{
    private readonly StatItem _util, _speed, _procs, _threads, _handles, _uptime, _user, _kernel, _dpc, _intr, _utility, _ctx, _sys, _ints, _queue;
    // Shown only once the sensor has given a value: most desktops have none reachable without a driver.
    private readonly StatItem _temp = new("Температура", true);
    private double _lastTemp;
    private bool _showCores = Settings.Get(nameof(ShowCores)), _hasTemp;
    private int _coreColumns = 4;

    public CpuSection() : base("cpu", "ЦП", Palette.Cpu)
    {
        MainChart = [Util, Kernel];
        FreqChart = [Freq];
        TempChart = [Temp];
        _util = L("Завантаження", true);
        _speed = L("Швидкість", true);
        _procs = L("Процеси", true);
        _threads = L("Потоки", true);
        _handles = L("Дескриптори", true);
        _uptime = L("Час роботи", true);
        _user = L("Режим користувача");
        _kernel = L("Режим ядра");
        _dpc = L("DPC");
        _intr = L("Переривання");
        _utility = L("Processor Utility");
        _ctx = L("Перемикань контексту/с");
        _sys = L("Системних викликів/с");
        _ints = L("Переривань/с");
        _queue = L("Черга процесора");
    }

    public ChartSeries Util { get; } = new(Palette.Cpu);
    public ChartSeries Kernel { get; } = new(Palette.CpuKernel, thickness: 0.8);
    public ChartSeries Freq { get; } = new(Palette.Freq);
    public ChartSeries[] MainChart { get; }
    public ChartSeries[] FreqChart { get; }
    public ChartSeries Temp { get; } = new(Palette.Temp);
    public ChartSeries[] TempChart { get; }
    public override ChartSeries[] Mini => [Util];

    public bool HasTemp
    {
        get => _hasTemp;
        private set { if (Set(ref _hasTemp, value)) Raise(nameof(TempLen)); }
    }

    /// <summary>Width of the temperature chart next to the frequency chart (0 when there is no sensor).</summary>
    public GridLength TempLen => _hasTemp ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    public ObservableCollection<CoreVM> Cores { get; } = [];

    /// <summary>Per-core charts instead of the overall one; remembered between launches.</summary>
    public bool ShowCores
    {
        get => _showCores;
        set { if (Set(ref _showCores, value)) Settings.Set(nameof(ShowCores), value); }
    }
    public int CoreColumns { get => _coreColumns; private set => Set(ref _coreColumns, value); }

    public void Apply(SystemSample s, ProcessSnapshot p)
    {
        if (Cores.Count != s.CoreUtil.Length)
        {
            Cores.Clear();
            var eff = HardwareInfo.Cpu;
            for (int i = 0; i < s.CoreUtil.Length; i++)
            {
                string tag = "";
                if (eff.Hybrid && i < eff.EfficiencyClass.Length)
                    tag = eff.EfficiencyClass[i] == eff.EfficiencyClass.Take(s.CoreUtil.Length).Max() ? " · P" : " · E";
                Cores.Add(new CoreVM($"ЦП {i}{tag}"));
            }
            int n = Cores.Count;
            CoreColumns = n <= 4 ? 2 : n <= 8 ? 4 : n <= 16 ? 4 : n <= 24 ? 6 : n <= 32 ? 8 : (int)Math.Ceiling(Math.Sqrt(n * 1.6));
        }
        for (int i = 0; i < s.CoreUtil.Length; i++)
        {
            Cores[i].Util.Add(s.CoreUtil[i]);
            Cores[i].Kernel.Add(s.CoreKernel[i]);
            double ct = i < s.CoreTemp.Length ? s.CoreTemp[i] : double.NaN;
            Cores[i].Value = Fmt.Percent(s.CoreUtil[i]) + (double.IsNaN(ct) ? "" : "  ·  " + Fmt.Celsius(ct));
        }
        Util.Add(s.CpuTotal);
        Kernel.Add(s.CpuKernel);
        Freq.Add(double.IsNaN(s.FreqMhz) ? 0 : s.FreqMhz);

        double t = s.CpuTemp;
        if (!double.IsNaN(t))
        {
            _lastTemp = t;
            if (!HasTemp)
            {
                HasTemp = true;
                Live.Insert(Live.IndexOf(_speed) + 1, _temp);
            }
        }
        if (HasTemp) Temp.Add(_lastTemp);
        _temp.Value = Fmt.Celsius(t);

        Subtitle = $"{Fmt.Percent(s.CpuTotal)}  {Fmt.Mhz(s.FreqMhz)}" + (double.IsNaN(t) ? "" : "  " + Fmt.Celsius(t));
        _util.Value = Fmt.Percent(s.CpuTotal);
        _speed.Value = Fmt.Mhz(s.FreqMhz);
        _procs.Value = Fmt.Number(p.Items.Count);
        _threads.Value = Fmt.Number(p.ThreadCount);
        _handles.Value = Fmt.Number(p.HandleCount);
        _uptime.Value = Fmt.Duration(s.Uptime);
        _user.Value = Fmt.Percent(s.CpuUser, 1);
        _kernel.Value = Fmt.Percent(s.CpuKernel, 1);
        _dpc.Value = Fmt.Percent(s.CpuDpc, 2);
        _intr.Value = Fmt.Percent(s.CpuInterrupt, 2);
        _utility.Value = Fmt.Percent(s.Utility, 1);
        _ctx.Value = Fmt.Number(s.CtxSwitches);
        _sys.Value = Fmt.Number(s.Syscalls);
        _ints.Value = Fmt.Number(s.Interrupts);
        _queue.Value = Fmt.Number(s.QueueLength);
    }

    public override void ApplyStatic()
    {
        var c = HardwareInfo.Cpu;
        HeaderRight = c.Name;
        double baseMhz = SystemCollector.BaseMhz > 0 ? SystemCollector.BaseMhz : c.BaseMhz;
        string cores = c.Hybrid ? $"{c.Cores} ({c.PCores} P + {c.ECores} E)" : c.Cores.ToString();
        SetInfo(
            ("Модель", c.Name),
            ("Базова швидкість", Fmt.Mhz(baseMhz)),
            ("Сокети", c.Sockets.ToString()),
            ("Ядра", cores),
            ("Логічні процесори", c.Logical.ToString()),
            ("Hyper-Threading / SMT", c.Smt ? "Так" : "Ні"),
            ("NUMA-вузли", c.NumaNodes.ToString()),
            ("Віртуалізація", c.Virtualization),
            ("Кеш L1", c.L1 > 0 ? Fmt.Bytes(c.L1) : ""),
            ("Кеш L2", c.L2 > 0 ? Fmt.Bytes(c.L2) : ""),
            ("Кеш L3", c.L3 > 0 ? Fmt.Bytes(c.L3) : ""),
            ("Датчик температури", SystemCollector.TempSource));
        // Re-label cores now that efficiency classes are known.
        if (c.Hybrid) Cores.Clear();
    }
}

// ───────────────────────────── Memory ─────────────────────────────
public sealed class MemorySection : PerfSection
{
    private readonly StatItem _used, _avail, _commit, _cached, _paged, _nonpaged, _compressed, _modified, _standby, _free, _faults, _hard, _pages, _pagefile;
    private double _total = 1, _commitLimit = 1;
    private GridLength _inUseLen, _modLen, _standbyLen, _freeLen;
    private string _inUseText = "", _modText = "", _standbyText = "", _freeText = "";

    public MemorySection() : base("mem", "Пам'ять", Palette.Memory)
    {
        UsedChart = [Used];
        CommitChart = [Commit];
        FaultsChart = [HardFaults];
        _used = L("Використовується", true);
        _compressed = L("Стиснена", true);
        _avail = L("Доступно", true);
        _commit = L("Виділено", true);
        _cached = L("Кешовано", true);
        _paged = L("Вивантажуваний пул");
        _nonpaged = L("Невивантажуваний пул");
        _modified = L("Змінена");
        _standby = L("Резервна (standby)");
        _free = L("Вільна");
        _faults = L("Помилок сторінок/с");
        _hard = L("Жорстких помилок/с");
        _pages = L("Сторінок/с");
        _pagefile = L("Файл підкачки");
    }

    public ChartSeries Used { get; } = new(Palette.Memory);
    public ChartSeries Commit { get; } = new(Palette.Commit);
    public ChartSeries HardFaults { get; } = new(Palette.Memory);
    public ChartSeries[] UsedChart { get; }
    public ChartSeries[] CommitChart { get; }
    public ChartSeries[] FaultsChart { get; }
    public override ChartSeries[] Mini => [Used];
    public override double MiniMax => _total;

    public double Total { get => _total; private set { if (Set(ref _total, value)) Raise(nameof(MiniMax)); } }
    public double CommitLimit { get => _commitLimit; private set => Set(ref _commitLimit, value); }

    public GridLength InUseLen { get => _inUseLen; private set => Set(ref _inUseLen, value); }
    public GridLength ModifiedLen { get => _modLen; private set => Set(ref _modLen, value); }
    public GridLength StandbyLen { get => _standbyLen; private set => Set(ref _standbyLen, value); }
    public GridLength FreeLen { get => _freeLen; private set => Set(ref _freeLen, value); }
    public string InUseText { get => _inUseText; private set => Set(ref _inUseText, value); }
    public string ModifiedText { get => _modText; private set => Set(ref _modText, value); }
    public string StandbyText { get => _standbyText; private set => Set(ref _standbyText, value); }
    public string FreeText { get => _freeText; private set => Set(ref _freeText, value); }

    public void Apply(SystemSample s, ProcessSnapshot p)
    {
        Total = s.MemTotal;
        CommitLimit = s.CommitLimit;
        if (HardwareInfo.Loaded && _staticTotal != s.MemTotal) ApplyStatic();
        double used = s.MemTotal - s.MemAvail;
        Used.Add(used);
        Commit.Add(s.CommitTotal);
        HardFaults.Add(double.IsNaN(s.PageReads) ? 0 : s.PageReads);

        double modified = double.IsNaN(s.Modified) ? 0 : s.Modified;
        double inUse = Math.Max(0, used - modified);
        double free = double.IsNaN(s.FreeZero) ? 0 : s.FreeZero;
        double standby = Math.Max(0, s.MemAvail - free);
        InUseLen = new GridLength(inUse, GridUnitType.Star);
        ModifiedLen = new GridLength(modified, GridUnitType.Star);
        StandbyLen = new GridLength(standby, GridUnitType.Star);
        FreeLen = new GridLength(free, GridUnitType.Star);
        InUseText = Fmt.Bytes(inUse);
        ModifiedText = Fmt.Bytes(modified);
        StandbyText = Fmt.Bytes(standby);
        FreeText = Fmt.Bytes(free);

        double pct = s.MemTotal > 0 ? used * 100.0 / s.MemTotal : 0;
        Subtitle = $"{Fmt.Bytes(used)} / {Fmt.Bytes(s.MemTotal)} ({Fmt.Percent(pct)})";
        _used.Value = $"{Fmt.Bytes(used)} ({Fmt.Percent(pct)})";
        _compressed.Value = Fmt.Bytes(p.CompressedBytes);
        _avail.Value = Fmt.Bytes(s.MemAvail);
        _commit.Value = $"{Fmt.Bytes(s.CommitTotal)} / {Fmt.Bytes(s.CommitLimit)}";
        _cached.Value = Fmt.Bytes(standby + modified);
        _paged.Value = Fmt.Bytes(s.PagedPool);
        _nonpaged.Value = Fmt.Bytes(s.NonPagedPool);
        _modified.Value = Fmt.Bytes(modified);
        _standby.Value = Fmt.Bytes(standby);
        _free.Value = Fmt.Bytes(free);
        _faults.Value = Fmt.Number(s.PageFaults);
        _hard.Value = Fmt.Number(s.PageReads);
        _pages.Value = Fmt.Number(s.PagesPerSec);
        _pagefile.Value = Fmt.Percent(s.PageFileUsage, 1) + " використано";
    }

    private double _staticTotal;

    public override void ApplyStatic()
    {
        if (Total <= 1) return; // wait for the first sample
        _staticTotal = Total;
        var m = HardwareInfo.Memory;
        double reserved = m.Installed > Total ? m.Installed - Total : 0;
        var first = m.Modules.FirstOrDefault();
        HeaderRight = m.Installed > 0 ? $"{Fmt.Bytes(m.Installed, 0)} {first?.Type}".Trim() : "";
        var items = new List<(string, string)>
        {
            ("Встановлено", m.Installed > 0 ? Fmt.Bytes(m.Installed, 0) : ""),
            ("Доступно для ОС", Fmt.Bytes(Total)),
            ("Апаратно зарезервовано", reserved > 0 ? Fmt.Bytes(reserved) : ""),
            ("Тип", first?.Type ?? ""),
            ("Швидкість", first == null ? "" : $"{first.ConfiguredSpeed} МТ/с" + (first.Speed != first.ConfiguredSpeed && first.Speed > 0 ? $" (номінал {first.Speed})" : "")),
            ("Використано гнізд", m.Slots > 0 ? $"{m.Modules.Count} з {m.Slots}" : m.Modules.Count.ToString()),
            ("Форм-фактор", first?.FormFactor ?? ""),
        };
        foreach (var mod in m.Modules)
            items.Add((string.IsNullOrEmpty(mod.Locator) ? "Модуль" : mod.Locator,
                $"{Fmt.Bytes(mod.Capacity, 0)} · {mod.Manufacturer} {mod.PartNumber}".Trim()));
        SetInfo(items.ToArray());
    }
}

// ───────────────────────────── Disk ─────────────────────────────
public sealed class DiskSection : PerfSection
{
    private readonly StatItem _active, _resp, _read, _write, _riops, _wiops, _queue;
    private string _letters = "";
    private int _ticks;

    public DiskSection(int number, string letters) : base("disk" + number, "", Palette.Disk)
    {
        Number = number;
        ActiveChart = [Active];
        TransferChart = [Read, Write];
        ResponseChart = [Response];
        _active = L("Активний час", true);
        _resp = L("Сер. час відгуку", true);
        _read = L("Швидкість читання", true);
        _write = L("Швидкість запису", true);
        _riops = L("Операцій читання/с");
        _wiops = L("Операцій запису/с");
        _queue = L("Черга");
        SetLetters(letters);
    }

    public int Number { get; }
    public ChartSeries Active { get; } = new(Palette.Disk);
    public ChartSeries Read { get; } = new(Palette.Disk);
    public ChartSeries Write { get; } = new(Palette.DiskWrite, fill: false, dashed: true);
    public ChartSeries Response { get; } = new(Palette.Disk);
    public ChartSeries[] ActiveChart { get; }
    public ChartSeries[] TransferChart { get; }
    public ChartSeries[] ResponseChart { get; }
    public override ChartSeries[] Mini => [Active];

    private void SetLetters(string letters)
    {
        _letters = letters;
        Title = string.IsNullOrWhiteSpace(letters) ? $"Диск {Number}" : $"Диск {Number} ({letters})";
    }

    public void Apply(DiskSample d)
    {
        if (d.Letters != _letters) { SetLetters(d.Letters); ApplyStatic(); }
        Active.Add(d.Active);
        Read.Add(d.ReadBps);
        Write.Add(d.WriteBps);
        Response.Add(d.ResponseMs);
        var media = HardwareInfo.Disks.FirstOrDefault(x => x.Number == Number)?.Media;
        Subtitle = $"{media} {Fmt.Percent(d.Active)}".Trim();
        Subtitle2 = $"R {Fmt.Rate(d.ReadBps)}  W {Fmt.Rate(d.WriteBps)}";
        _active.Value = Fmt.Percent(d.Active);
        _resp.Value = Fmt.Ms(d.ResponseMs);
        _read.Value = Fmt.Rate(d.ReadBps);
        _write.Value = Fmt.Rate(d.WriteBps);
        _riops.Value = Fmt.Number(d.ReadIops);
        _wiops.Value = Fmt.Number(d.WriteIops);
        _queue.Value = d.Queue.ToString("0", Fmt.Culture);
        if (++_ticks % 15 == 0) ApplyStatic(); // refresh free space
    }

    public override void ApplyStatic()
    {
        var hw = HardwareInfo.Disks.FirstOrDefault(x => x.Number == Number);
        HeaderRight = hw?.Model ?? "";
        var items = new List<(string, string)>
        {
            ("Модель", hw?.Model ?? ""),
            ("Тип", hw?.Media ?? ""),
            ("Шина", hw?.Bus ?? ""),
            ("Ємність", hw != null && hw.Size > 0 ? Fmt.Bytes(hw.Size, 0) : ""),
        };
        string sys = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
        bool isSystem = false;
        foreach (var letter in _letters.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (letter.Equals(sys, StringComparison.OrdinalIgnoreCase)) isSystem = true;
            try
            {
                var di = new DriveInfo(letter);
                if (di.IsReady)
                    items.Add(($"Том {letter}", $"{Fmt.Bytes(di.AvailableFreeSpace)} вільно з {Fmt.Bytes(di.TotalSize)} · {di.DriveFormat}"
                        + (string.IsNullOrEmpty(di.VolumeLabel) ? "" : $" · «{di.VolumeLabel}»")));
            }
            catch { }
        }
        items.Add(("Системний диск", isSystem ? "Так" : "Ні"));
        SetInfo(items.ToArray());
    }
}

// ───────────────────────────── Network ─────────────────────────────
public sealed class NetSection : PerfSection
{
    private readonly StatItem _send, _recv, _psent, _precv, _total, _errors;
    private NetworkInterface? _nic;
    private int _ticks;

    public NetSection(NetSample n) : base("net:" + n.Id, n.Name, Palette.NetRecv)
    {
        Chart = [Recv, Send];
        _nic = n.Nic;
        _send = L("Надсилання", true);
        _recv = L("Отримання", true);
        _psent = L("Пакетів надіслано/с");
        _precv = L("Пакетів отримано/с");
        _total = L("Всього (надіслано / отримано)");
        _errors = L("Помилки / відкинуто");
        HeaderRight = n.Description;
        ApplyStatic();
    }

    public ChartSeries Send { get; } = new(Palette.NetSend, fill: false, dashed: true);
    public ChartSeries Recv { get; } = new(Palette.NetRecv);
    public ChartSeries[] Chart { get; }
    public override ChartSeries[] Mini => [Recv, Send];
    public override double MiniMax => double.NaN;

    public void Apply(NetSample n)
    {
        _nic = n.Nic ?? _nic;
        Send.Add(n.SendBps);
        Recv.Add(n.RecvBps);
        Subtitle = TypeName(n.Type);
        Subtitle2 = $"↑ {Fmt.Bits(n.SendBps)}  ↓ {Fmt.Bits(n.RecvBps)}";
        _send.Value = Fmt.Bits(n.SendBps);
        _recv.Value = Fmt.Bits(n.RecvBps);
        _psent.Value = Fmt.Number(n.PacketsSentPerSec);
        _precv.Value = Fmt.Number(n.PacketsRecvPerSec);
        _total.Value = $"{Fmt.Bytes(n.SentTotal)} / {Fmt.Bytes(n.RecvTotal)}";
        _errors.Value = $"{Fmt.Number(n.Errors)} / {Fmt.Number(n.Discards)}";
        if (++_ticks % 15 == 0) ApplyStatic();
    }

    private static string TypeName(NetworkInterfaceType t) => t switch
    {
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "Ethernet",
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ppp => "PPP",
        NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "Мобільна мережа",
        _ => t.ToString()
    };

    public override void ApplyStatic()
    {
        var n = _nic;
        if (n == null) return;
        try
        {
            var ip = n.GetIPProperties();
            var v4 = ip.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => $"{a.Address}/{a.PrefixLength}");
            var v6 = ip.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)
                .Select(a => a.Address.ToString());
            var mac = n.GetPhysicalAddress().GetAddressBytes();
            bool dhcp = false;
            try { dhcp = ip.GetIPv4Properties()?.IsDhcpEnabled == true; } catch { }
            SetInfo(
                ("Адаптер", n.Description),
                ("Тип", TypeName(n.NetworkInterfaceType)),
                ("Швидкість лінку", Fmt.LinkSpeed(n.Speed)),
                ("MAC-адреса", mac.Length > 0 ? string.Join("-", mac.Select(b => b.ToString("X2"))) : ""),
                ("IPv4", string.Join(", ", v4)),
                ("IPv6", string.Join("\n", v6)),
                ("Шлюз", string.Join(", ", ip.GatewayAddresses.Select(g => g.Address.ToString()))),
                ("DNS-сервери", string.Join(", ", ip.DnsAddresses.Select(d => d.ToString()))),
                ("DNS-суфікс", ip.DnsSuffix),
                ("DHCP", dhcp ? "Увімкнено" : "Вимкнено"));
        }
        catch { }
    }
}

// ───────────────────────────── GPU ─────────────────────────────
public sealed class EngineVM : ObservableObject
{
    private string _value = "";
    public EngineVM(string name) { Name = name; Chart = [Series]; }
    public string Name { get; }
    public ChartSeries Series { get; } = new(Palette.Gpu);
    public ChartSeries[] Chart { get; }
    public string Value { get => _value; set => Set(ref _value, value); }
}

public sealed class GpuSection : PerfSection
{
    private readonly StatItem _util, _ded, _shared;
    // Shown once the driver has reported a temperature (discrete GPUs; integrated ones usually report none).
    private readonly StatItem _temp = new("Температура", true);
    private readonly GpuSample _first;
    private double _dedTotal = 1, _sharedTotal = 1, _lastTemp;
    private bool _hasTemp;

    public GpuSection(int index, GpuSample g) : base("gpu:" + g.Key, $"GPU {index}", Palette.Gpu)
    {
        _first = g;
        DedicatedChart = [Dedicated];
        SharedChart = [Shared];
        TempChart = [Temp];
        _util = L("Завантаження", true);
        _ded = L("Виділена пам'ять GPU", true);
        _shared = L("Спільна пам'ять GPU", true);
        HeaderRight = g.Name;
        ApplyStatic();
    }

    public ChartSeries Util { get; } = new(Palette.Gpu);
    public ChartSeries Dedicated { get; } = new(Palette.Gpu);
    public ChartSeries Shared { get; } = new(Palette.Gpu);
    public ChartSeries[] DedicatedChart { get; }
    public ChartSeries[] SharedChart { get; }
    public ChartSeries Temp { get; } = new(Palette.Temp);
    public ChartSeries[] TempChart { get; }

    public bool HasTemp
    {
        get => _hasTemp;
        private set { if (Set(ref _hasTemp, value)) Raise(nameof(TempLen)); }
    }

    /// <summary>Width of the temperature chart beside the memory charts (0 when the driver reports none).</summary>
    public GridLength TempLen => _hasTemp ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    public ObservableCollection<EngineVM> Engines { get; } = [];
    public override ChartSeries[] Mini => [Util];
    public double DedicatedTotal { get => _dedTotal; private set => Set(ref _dedTotal, value); }
    public double SharedTotal { get => _sharedTotal; private set => Set(ref _sharedTotal, value); }

    public void Apply(GpuSample g)
    {
        Util.Add(g.Util);
        Dedicated.Add(g.DedicatedUsed);
        Shared.Add(g.SharedUsed);
        DedicatedTotal = g.DedicatedTotal > 0 ? g.DedicatedTotal : double.NaN;
        SharedTotal = g.SharedTotal > 0 ? g.SharedTotal : double.NaN;

        foreach (var (name, _) in g.Engines)
            if (Engines.All(e => e.Name != name))
            {
                var vm = new EngineVM(name);
                // keep 3D first, then alphabetical
                int idx = 0;
                while (idx < Engines.Count && Order(Engines[idx].Name).CompareTo(Order(name)) < 0) idx++;
                Engines.Insert(idx, vm);
            }
        foreach (var e in Engines)
        {
            double v = g.Engines.GetValueOrDefault(e.Name);
            e.Series.Add(v);
            e.Value = Fmt.Percent(v);
        }
        double t = g.Temp;
        if (!double.IsNaN(t))
        {
            _lastTemp = t;
            if (!HasTemp)
            {
                HasTemp = true;
                Live.Insert(Live.IndexOf(_util) + 1, _temp);
            }
        }
        if (HasTemp) Temp.Add(_lastTemp);
        _temp.Value = Fmt.Celsius(t);

        Subtitle = HeaderRight.Length > 26 ? HeaderRight[..26] + "…" : HeaderRight;
        Subtitle2 = Fmt.Percent(g.Util) + (double.IsNaN(t) ? "" : $" ({Fmt.Celsius(t)})"); // like Task Manager: 3% (48 °C)
        _util.Value = Fmt.Percent(g.Util);
        _ded.Value = g.DedicatedTotal > 0 ? $"{Fmt.Bytes(g.DedicatedUsed)} / {Fmt.Bytes(g.DedicatedTotal)}" : Fmt.Bytes(g.DedicatedUsed);
        _shared.Value = g.SharedTotal > 0 ? $"{Fmt.Bytes(g.SharedUsed)} / {Fmt.Bytes(g.SharedTotal)}" : Fmt.Bytes(g.SharedUsed);
    }

    private static string Order(string name) => name.Equals("3D", StringComparison.OrdinalIgnoreCase) ? "0" : "1" + name;

    public override void ApplyStatic()
    {
        var g = _first;
        var hw = HardwareInfo.Gpus.FirstOrDefault(x => x.Name.Equals(g.Name, StringComparison.OrdinalIgnoreCase));
        string vendor = g.Adapter?.VendorId switch
        {
            0x10DE => "NVIDIA", 0x1002 => "AMD", 0x8086 => "Intel", 0x1414 => "Microsoft", 0x5143 => "Qualcomm", null => "", var v => $"0x{v:X4}"
        };
        SetInfo(
            ("Назва", g.Name),
            ("Виробник", vendor),
            ("Версія драйвера", hw?.DriverVersion ?? ""),
            ("Дата драйвера", hw?.DriverDate ?? ""),
            ("Виділена пам'ять", g.DedicatedTotal > 0 ? Fmt.Bytes(g.DedicatedTotal) : ""),
            ("Спільна пам'ять", g.SharedTotal > 0 ? Fmt.Bytes(g.SharedTotal) : ""),
            ("LUID", g.Key.Replace("luid_", "")));
    }
}

// ───────────────────────────── Container ─────────────────────────────
public sealed class PerformanceViewModel : ObservableObject
{
    private PerfSection? _selected;

    public PerformanceViewModel()
    {
        Sections.Add(Cpu);
        Sections.Add(Memory);
        _selected = Cpu;
    }

    public CpuSection Cpu { get; } = new();
    public MemorySection Memory { get; } = new();
    public ObservableCollection<PerfSection> Sections { get; } = [];
    public PerfSection? Selected { get => _selected; set => Set(ref _selected, value); }

    public void Apply(SystemSample s, ProcessSnapshot p)
    {
        Cpu.Apply(s, p);
        Memory.Apply(s, p);

        var desired = new List<PerfSection> { Cpu, Memory };
        foreach (var d in s.Disks)
        {
            var sec = Sections.OfType<DiskSection>().FirstOrDefault(x => x.Number == d.Number)
                      ?? NewSection(new DiskSection(d.Number, d.Letters));
            ((DiskSection)sec).Apply(d);
            desired.Add(sec);
        }
        foreach (var n in s.Nets)
        {
            var sec = Sections.FirstOrDefault(x => x.Key == "net:" + n.Id) ?? NewSection(new NetSection(n));
            ((NetSection)sec).Apply(n);
            desired.Add(sec);
        }
        int gi = 0;
        foreach (var g in s.Gpus)
        {
            var sec = Sections.FirstOrDefault(x => x.Key == "gpu:" + g.Key) ?? NewSection(new GpuSection(gi, g));
            ((GpuSection)sec).Apply(g);
            desired.Add(sec);
            gi++;
        }
        SyncSections(desired);
    }

    private static PerfSection NewSection(PerfSection s)
    {
        if (HardwareInfo.Loaded) s.ApplyStatic();
        return s;
    }

    private void SyncSections(List<PerfSection> desired)
    {
        if (desired.SequenceEqual(Sections)) return;
        var selected = Selected;
        for (int i = Sections.Count - 1; i >= 0; i--)
            if (!desired.Contains(Sections[i])) Sections.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            int cur = Sections.IndexOf(desired[i]);
            if (cur == i) continue;
            if (cur >= 0) Sections.Move(cur, i);
            else Sections.Insert(i, desired[i]);
        }
        Selected = selected != null && Sections.Contains(selected) ? selected : Cpu;
    }

    public void ApplyStatic()
    {
        foreach (var s in Sections) s.ApplyStatic();
    }
}
