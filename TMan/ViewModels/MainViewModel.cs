using System.Diagnostics;
using System.Windows.Threading;
using TMan.Controls;
using TMan.Core;

namespace TMan.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    public static readonly (string Name, double Seconds)[] Intervals =
        [("0,5 с", 0.5), ("1 с", 1), ("2 с", 2), ("5 с", 5), ("Пауза", 0)];

    public static readonly (string Name, double Seconds)[] HistoryRanges =
        [("1 хв", 60), ("5 хв", 300), ("15 хв", 900), ("1 год", 3600)];

    private readonly DispatcherTimer _timer;
    private ProcessCollector? _proc;
    private SystemCollector? _sys;
    private bool _busy;
    private int _intervalIndex = 1, _historyIndex;
    private int _tab;
    private int _tick;
    private string _statusCpu = "", _statusMem = "", _statusCounts = "", _statusUptime = "";
    private bool _topmost;
    private bool _navCollapsed = Settings.Get(nameof(NavCollapsed));
    private bool _suspended, _started;
    private long _suspendedAt;

    public MainViewModel()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync();
        Startup.RunningPathsProvider = () => Processes.RunningPaths;
        UpdateVisiblePoints();
    }

    public ProcessesViewModel Processes { get; } = new();
    public PerformanceViewModel Performance { get; } = new();
    public StartupViewModel Startup { get; } = new();
    public ServicesViewModel Services { get; } = new();

    public bool IsAdmin => Privileges.IsAdmin;
    public string AdminText => IsAdmin ? "Адміністратор" : "Звичайні права";
    public IEnumerable<string> IntervalNames => Intervals.Select(i => i.Name);
    public IEnumerable<string> HistoryNames => HistoryRanges.Select(i => i.Name);

    public int IntervalIndex
    {
        get => _intervalIndex;
        set
        {
            if (!Set(ref _intervalIndex, value)) return;
            double sec = Intervals[value].Seconds;
            if (sec > 0) _timer.Interval = TimeSpan.FromSeconds(sec);
            UpdateTimer();
            UpdateVisiblePoints();
        }
    }

    public int HistoryIndex
    {
        get => _historyIndex;
        set { if (Set(ref _historyIndex, value)) UpdateVisiblePoints(); }
    }

    public int SelectedTab
    {
        get => _tab;
        set
        {
            if (!Set(ref _tab, value)) return;
            if (value == 2 && Startup.Items.Count == 0) _ = Startup.RefreshAsync();
        }
    }

    public bool Topmost { get => _topmost; set => Set(ref _topmost, value); }
    /// <summary>The navigation pane shows only icons; remembered between launches.</summary>
    public bool NavCollapsed
    {
        get => _navCollapsed;
        set { if (Set(ref _navCollapsed, value)) Settings.Set(nameof(NavCollapsed), value); }
    }

    public string StatusCpu { get => _statusCpu; private set => Set(ref _statusCpu, value); }
    public string StatusMem { get => _statusMem; private set => Set(ref _statusMem, value); }
    public string StatusCounts { get => _statusCounts; private set => Set(ref _statusCounts, value); }
    public string StatusUptime { get => _statusUptime; private set => Set(ref _statusUptime, value); }

    /// <summary>Per-tick cost: system collect, process collect, UI apply (ms). Used by the self-test.</summary>
    public List<(double sys, double proc, double ui)> Timings { get; } = [];

    /// <summary>Raised after each sample has been applied (used by the screenshot self-test).</summary>
    public event Action<int>? Sampled;

    public string HistoryText => HistoryRanges[_historyIndex].Seconds switch
    {
        < 60 => $"{HistoryRanges[_historyIndex].Seconds} с",
        60 => "60 секунд",
        < 3600 => $"{HistoryRanges[_historyIndex].Seconds / 60} хвилин",
        _ => "1 година"
    };

    private void UpdateVisiblePoints()
    {
        double interval = Intervals[_intervalIndex].Seconds;
        if (interval <= 0) interval = 1;
        ChartSettings.VisiblePoints = (int)Math.Clamp(HistoryRanges[_historyIndex].Seconds / interval, 10, ChartSettings.HistoryCapacity);
        Raise(nameof(HistoryText));
        ChartSettings.RaiseTick();
    }

    public async Task StartAsync(WarmStart warm)
    {
        // The process list first; rates, services and the other pages follow with the first full tick.
        await Dispatcher.Yield(DispatcherPriority.Background); // let the window paint before filling the grid
        (_proc, var first) = await warm.Processes;
        var ui = Dispatcher.CurrentDispatcher;
        _proc.IconsLoaded += () => ui.BeginInvoke(Processes.RefreshIcons, DispatcherPriority.Background);
        Processes.Apply(first, Services.ByPid);
        Processes.RefreshIcons(); // batches finished before the subscription
        StartupTrace.Mark("list");
        _sys = await warm.System;
        var (status, configs) = await warm.Services;
        _ = Task.Run(HardwareInfo.Load).ContinueWith(_ => Performance.ApplyStatic(), TaskScheduler.FromCurrentSynchronizationContext());
        await Services.RefreshAsync(false, status, configs);
        await TickAsync();
        _started = true;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (_started && !_suspended && Intervals[_intervalIndex].Seconds > 0) _timer.Start();
        else _timer.Stop();
    }

    /// <summary>The window is hidden: stop sampling, so that background mode costs no CPU.</summary>
    public void Suspend()
    {
        if (_suspended) return;
        _suspended = true;
        _suspendedAt = Environment.TickCount64;
        UpdateTimer();
    }

    /// <summary>The window is shown again: refresh at once, without averaging rates over the hidden time.</summary>
    public async Task ResumeAsync()
    {
        if (!_suspended) return;
        _suspended = false;
        if (!_started) return; // StartAsync goes on by itself
        if (Intervals[_intervalIndex].Seconds <= 0) return; // paused by the user
        if (Environment.TickCount64 - _suspendedAt > 3000 && !_busy && _proc is { } proc && _sys is { } sys)
        {
            _busy = true;
            try
            {
                await Task.Run(() => { sys.Collect(); proc.Collect(null); }); // new baseline for the counters
                await Task.Delay(250);
            }
            finally { _busy = false; }
            ChartSettings.StartNewHistory();
        }
        await TickAsync();
        UpdateTimer();
        _ = Services.RefreshAsync();
    }

    public async Task TickAsync()
    {
        if (_busy || _proc == null || _sys == null) return;
        _busy = true;
        try
        {
            var proc = _proc;
            var sys = _sys;
            var (s, p, sysMs, procMs) = await Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var ss = sys.Collect();
                double a = sw.Elapsed.TotalMilliseconds;
                var ps = proc.Collect(ss.GpuByPid);
                return (ss, ps, a, sw.Elapsed.TotalMilliseconds - a);
            });

            var swUi = Stopwatch.StartNew();
            Processes.Apply(p, Services.ByPid);
            Performance.Apply(s, p);
            if (Timings.Count < 200) Timings.Add((sysMs, procMs, swUi.Elapsed.TotalMilliseconds));

            double memPct = s.MemTotal > 0 ? (s.MemTotal - s.MemAvail) * 100.0 / s.MemTotal : 0;
            StatusCpu = $"ЦП {Fmt.Percent(s.CpuTotal)}";
            StatusMem = $"Пам'ять {Fmt.Percent(memPct)} ({Fmt.Bytes(s.MemTotal - s.MemAvail)} / {Fmt.Bytes(s.MemTotal)})";
            StatusCounts = $"Процесів {p.Items.Count} · потоків {Fmt.Number(p.ThreadCount)} · дескрипторів {Fmt.Number(p.HandleCount)}";
            StatusUptime = $"Час роботи {Fmt.Duration(s.Uptime)}";

            ChartSettings.RaiseTick();

            _tick++;
            if (_tick % 3 == 0) _ = Services.RefreshAsync();
            if ((_tab == 2 || _tick % 5 == 0) && Startup.Items.Count > 0) Startup.UpdateRunning(Processes.RunningPaths);
            Sampled?.Invoke(_tick);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally { _busy = false; }
    }

    public void Dispose()
    {
        _timer.Stop();
        _proc?.Dispose();
        _sys?.Dispose();
    }
}
