using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TMan.ViewModels;
using TMan.Views;

namespace TMan;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private ServicesView? _servicesView;
    private StartupView? _startupView;
    private readonly string? _snapDir;
    private Core.Resident? _signal;
    private bool _resident, _exiting;
    private bool _warmingUp; // started hidden: laid out off-screen, then hidden

    public MainWindow(string[] args, Core.WarmStart warm)
    {
        InitializeComponent();
        Tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == Tabs) EnsureTab(Tabs.SelectedIndex); };
        DataContext = _vm;
        int i = Array.IndexOf(args, "--snap");
        if (i >= 0 && i + 1 < args.Length) _snapDir = args[i + 1];
        // Windows opens Task Manager with "/startup" from Settings/msconfig; via the IFEO hook that lands here.
        if (Core.ElevatedLauncher.WantsStartupTab(args))
            _vm.SelectedTab = 2;
        // Started by the scheduler service, which has no foreground rights: take the front ourselves.
        if (Core.ElevatedLauncher.IsHandOff(args))
            ContentRendered += (_, _) => Core.ProcessActions.SwitchTo(new System.Windows.Interop.WindowInteropHelper(this).Handle);

        ProcessesView.GoToServicesRequested += pid =>
        {
            _vm.SelectedTab = 3;
            EnsureTab(3);
            _servicesView!.ShowPid(pid);
        };

        Loaded += async (_, _) =>
        {
            await _vm.StartAsync(warm);
            if (Core.StartupTrace.Enabled)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Core.StartupTrace.Mark("data");
                Core.StartupTrace.Finish();
                Close();
                return;
            }
            if (_snapDir != null) await SnapshotAllAsync(_snapDir);
            if (_warmingUp)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                if (!_warmingUp) return; // asked to show meanwhile
                LeaveWarmUp();
                Hide();
            }
        };
        Closing += (_, e) =>
        {
            if (_resident && !_exiting)
            {
                e.Cancel = true;
                Hide();
                _vm.Suspend();
                return;
            }
            _signal?.Dispose();
            _vm.Dispose();
        };
    }

    // ───────── background mode ─────────

    /// <summary>Lets later launches activate this window; with background mode on, also keeps it alive when closed.</summary>
    internal void EnableResident(string[] args)
    {
        _resident = Core.Resident.IsEnabled(args);
        CreateSignal();
        if (!Core.Resident.IsBackgroundStart(args)) return;
        // Show once where nobody sees it: the first show builds the visual tree, which is the slow part.
        _warmingUp = true;
        _vm.Suspend();
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -20000;
        ShowActivated = ShowInTaskbar = false;
    }

    private void CreateSignal()
    {
        _signal = new Core.Resident(_resident);
        _signal.ShowRequested += BringUp;
        _signal.ExitRequested += () => { AllowClose(); Close(); };
    }

    private void LeaveWarmUp()
    {
        _warmingUp = false;
        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        ShowActivated = ShowInTaskbar = true;
    }

    private void BringUp(bool startupTab)
    {
        if (_warmingUp) LeaveWarmUp();
        if (startupTab) _vm.SelectedTab = 2;
        Show();
        Core.ProcessActions.SwitchTo(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        _ = _vm.ResumeAsync();
    }

    /// <summary>The next Close() really closes (exit command, sign-out).</summary>
    internal void AllowClose() => _exiting = true;

    /// <summary>Pages other than the process list are built on first use: they would only slow the start down.</summary>
    private void EnsureTab(int index)
    {
        if (index is < 1 or > 3 || Tabs.Items[index] is not TabItem { Content: null } tab) return;
        switch (index)
        {
            case 1:
                tab.Content = new PerformanceView { DataContext = _vm.Performance };
                break;
            case 2:
                tab.Content = _startupView = new StartupView { DataContext = _vm.Startup };
                break;
            case 3:
                tab.Content = _servicesView = new ServicesView { DataContext = _vm.Services };
                _servicesView.GoToProcessRequested += pid =>
                {
                    _vm.SelectedTab = 0;
                    Dispatcher.BeginInvoke(() => ProcessesView.SelectPid(pid), DispatcherPriority.Background);
                };
                break;
        }
    }

    private void OnFind(object sender, ExecutedRoutedEventArgs e)
    {
        switch (_vm.SelectedTab)
        {
            case 0: ProcessesView.FocusSearch(); break;
            case 2: _startupView?.FocusSearch(); break;
            case 3: _servicesView?.FocusSearch(); break;
        }
    }

    private async void OnRefresh(object sender, ExecutedRoutedEventArgs e)
    {
        switch (_vm.SelectedTab)
        {
            case 2: await _vm.Startup.RefreshAsync(); break;
            case 3: await _vm.Services.RefreshAsync(reloadConfig: true); break;
            default: await _vm.TickAsync(); break;
        }
    }

    private void OnRestartAdmin(object sender, RoutedEventArgs e)
    {
        // Hand the single-instance lock to the elevated copy; take it back if UAC is cancelled.
        _signal?.Dispose(); // or the new process would just activate this window
        Core.SingleInstance.Release();
        if (Core.ElevatedLauncher.TryHandOff([]))
        {
            AllowClose();
            Application.Current.Shutdown();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            AllowClose();
            Application.Current.Shutdown();
        }
        catch (Win32Exception) // UAC prompt cancelled
        {
            Core.SingleInstance.TryAcquire();
            CreateSignal();
        }
    }

    // ───────── self-test: render every page to PNG and exit (TMan.exe --snap <dir>) ─────────
    private async Task SnapshotAllAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        await WaitTicks(12);
        File.WriteAllText(Path.Combine(dir, "timings.txt"), string.Join("\n",
            _vm.Timings.Select(t => $"sys {t.sys:F1} ms | proc {t.proc:F1} ms | ui {t.ui:F1} ms")));
        _vm.Processes.Selected = _vm.Processes.Items.OrderByDescending(p => p.WorkingSet).FirstOrDefault();
        await WaitTicks(2);
        Save(Path.Combine(dir, "1-processes.png"));
        _vm.NavCollapsed = true;
        await WaitTicks(1);
        Save(Path.Combine(dir, "1-processes-nav-collapsed.png"));
        _vm.NavCollapsed = false;

        // Tree view
        _vm.Processes.TreeMode = true;
        _vm.Processes.Selected = _vm.Processes.Items.FirstOrDefault(p => p.Name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase));
        await WaitTicks(1);
        if (_vm.Processes.Selected != null) ProcessesView.SelectPid(_vm.Processes.Selected.Pid);
        await WaitTicks(1);
        Save(Path.Combine(dir, "1-processes-tree.png"));
        _vm.Processes.TreeMode = false;

        // Process actions on a throw-away child process
        var log = new List<string>();
        var child = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false });
        if (child != null)
        {
            await WaitTicks(2);
            string Status() => _vm.Processes.FindByPid(child.Id)?.Status ?? "<немає у списку>";
            log.Add($"start: pid {child.Id}, у списку: {_vm.Processes.FindByPid(child.Id) != null}, статус «{Status()}»");
            log.Add("suspend: " + (Core.ProcessActions.Suspend(child.Id) ?? "OK"));
            await WaitTicks(2);
            log.Add($"після suspend статус «{Status()}»");
            log.Add("resume: " + (Core.ProcessActions.Resume(child.Id) ?? "OK"));
            await WaitTicks(2);
            log.Add($"після resume статус «{Status()}»");
            log.Add("priority BelowNormal: " + (Core.ProcessActions.SetPriority(child.Id, 0x4000) ?? "OK"));
            await WaitTicks(2);
            log.Add($"пріоритет «{_vm.Processes.FindByPid(child.Id)?.Priority}»");
            var aff = Core.ProcessActions.GetAffinity(child.Id);
            log.Add($"affinity: {aff?.process:X} / {aff?.system:X}; set 0x3: " + (Core.ProcessActions.SetAffinity(child.Id, 3) ?? "OK"));
            log.Add("kill: " + (Core.ProcessActions.Kill(child.Id) ?? "OK"));
            log.Add($"exited: {child.WaitForExit(3000)}");
            await WaitTicks(2);
            log.Add($"після kill у списку: {_vm.Processes.FindByPid(child.Id) != null}");
        }
        File.WriteAllLines(Path.Combine(dir, "actions.txt"), log);

        _vm.SelectedTab = 1;
        for (int s = 0; s < _vm.Performance.Sections.Count; s++)
        {
            _vm.Performance.Selected = _vm.Performance.Sections[s];
            await WaitTicks(1);
            Save(Path.Combine(dir, $"2-perf-{s}-{_vm.Performance.Sections[s].Key.Split(':')[0]}.png"));
        }
        _vm.Performance.Selected = _vm.Performance.Cpu;
        _vm.Performance.Cpu.ShowCores = true;
        await WaitTicks(1);
        Save(Path.Combine(dir, "2-perf-cores.png"));

        _vm.SelectedTab = 2;
        await _vm.Startup.EnsureLoadedAsync();
        File.WriteAllText(Path.Combine(dir, "startup.txt"),
            $"scan {_vm.Startup.ScanMs} ms, {_vm.Startup.Items.Count} items\n" +
            string.Join("\n", _vm.Startup.Items.Select(i => $"{i.Source} | {i.Name} | {i.StatusText} | {i.Publisher} | {i.Command}")));
        _vm.Startup.Selected = _vm.Startup.Items.FirstOrDefault();
        await WaitTicks(1);
        Save(Path.Combine(dir, "3-startup.png"));

        _vm.SelectedTab = 3;
        _vm.Services.Selected = _vm.Services.Items.FirstOrDefault(s => s.IsRunning);
        await WaitTicks(1);
        Save(Path.Combine(dir, "4-services.png"));
        Close();
    }

    private Task WaitTicks(int n)
    {
        var tcs = new TaskCompletionSource();
        int left = n;
        void Handler(int _)
        {
            if (--left > 0) return;
            _vm.Sampled -= Handler;
            Dispatcher.BeginInvoke(() => tcs.TrySetResult(), DispatcherPriority.ApplicationIdle);
        }
        _vm.Sampled += Handler;
        return tcs.Task;
    }

    private void Save(string file)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var size = new Size(Root.ActualWidth, Root.ActualHeight);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = Background is SolidColorBrush { Color.A: > 0 } b ? b : (Brush)(TryFindResource("ApplicationBackgroundBrush") ?? Brushes.White);
            dc.DrawRectangle(bg, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(Root), null, new Rect(size));
        }
        var rtb = new RenderTargetBitmap((int)(size.Width * dpi.DpiScaleX), (int)(size.Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
