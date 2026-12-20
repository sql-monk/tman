using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TMan.Controls;
using TMan.Core;
using TMan.ViewModels;

namespace TMan.Views;

public partial class ProcessesView : UserControl
{
    private readonly List<(StatItem item, Func<ProcessItem, string> get)> _info = [];
    private ProcessItem? _infoFor;

    public ProcessesView()
    {
        InitializeComponent();
        BuildColumns();
        GridBuilder.AttachColumnChooser(Grid);
        BuildPriorityMenu();
        DataContextChanged += (_, _) =>
        {
            if (Vm != null) Vm.PropertyChanged += OnVmChanged;
            UpdateSortGlyph();
        };
        ChartSettings.Tick += RefreshInfo;
    }

    private ProcessesViewModel? Vm => DataContext as ProcessesViewModel;
    private ProcessItem? Sel => Vm?.Selected;

    /// <summary>Raised when the user wants to see services hosted by a PID.</summary>
    public event Action<int>? GoToServicesRequested;

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    public void SelectPid(int pid)
    {
        if (Vm?.FindByPid(pid) is not { } item) return;
        Vm.Filter = "";
        Vm.Selected = item;
        Grid.ScrollIntoView(item);
        Grid.Focus();
    }

    private void BuildColumns()
    {
        var name = new DataGridTemplateColumn
        {
            Header = "Ім'я",
            CellTemplate = (DataTemplate)Resources["NameCell"],
            SortMemberPath = nameof(ProcessItem.Name),
            Width = new DataGridLength(230),
        };
        Grid.Columns.Add(name);
        GridBuilder.Add(Grid, "PID", "Pid", Col.Num, width: 70);
        GridBuilder.Add(Grid, "Стан", "Status", Col.Status, width: 100);
        GridBuilder.Add(Grid, "Тип", "Kind", width: 80);
        GridBuilder.Add(Grid, "ЦП", "Cpu", Col.PercentBlank, width: 64, heat: "100");
        GridBuilder.Add(Grid, "Час ЦП", "CpuTime", Col.CpuTime, false);
        GridBuilder.Add(Grid, "Пам'ять (прив.)", "PrivateWs", Col.Bytes, width: 118, heat: "4294967296");
        GridBuilder.Add(Grid, "Робочий набір", "WorkingSet", Col.Bytes, width: 116);
        GridBuilder.Add(Grid, "Виділено", "PrivateBytes", Col.Bytes, width: 95);
        GridBuilder.Add(Grid, "Пік роб. набору", "PeakWorkingSet", Col.Bytes, false, 110);
        GridBuilder.Add(Grid, "Пік виділеної", "PeakPrivateBytes", Col.Bytes, false, 110);
        GridBuilder.Add(Grid, "Віртуальна", "VirtualSize", Col.Bytes, false, 100);
        GridBuilder.Add(Grid, "Вивант. пул", "PagedPool", Col.Bytes, false);
        GridBuilder.Add(Grid, "Невивант. пул", "NonPagedPool", Col.Bytes, false, 100);
        GridBuilder.Add(Grid, "Помилок стор./с", "PageFaultsPerSec", Col.NumBlank, false, 105);
        GridBuilder.Add(Grid, "Жорстких пом./с", "HardFaultsPerSec", Col.NumBlank, false, 105);
        GridBuilder.Add(Grid, "Помилок стор.", "PageFaults", Col.Num, false, 100);
        GridBuilder.Add(Grid, "Читання/с", "IoReadPerSec", Col.Rate, width: 95, heat: "52428800");
        GridBuilder.Add(Grid, "Запис/с", "IoWritePerSec", Col.Rate, width: 95, heat: "52428800");
        GridBuilder.Add(Grid, "Інший I/O/с", "IoOtherPerSec", Col.Rate, false);
        GridBuilder.Add(Grid, "Прочитано", "IoReadTotal", Col.Bytes, false);
        GridBuilder.Add(Grid, "Записано", "IoWriteTotal", Col.Bytes, false);
        GridBuilder.Add(Grid, "GPU", "Gpu", Col.PercentBlank, width: 60, heat: "100");
        GridBuilder.Add(Grid, "Пам'ять GPU", "GpuDedicated", Col.BytesBlank, false, 95);
        GridBuilder.Add(Grid, "Потоки", "Threads", Col.Num, width: 68);
        GridBuilder.Add(Grid, "Дескриптори", "Handles", Col.Num, width: 104);
        GridBuilder.Add(Grid, "GDI", "GdiObjects", Col.NumBlank, false, 60);
        GridBuilder.Add(Grid, "USER", "UserObjects", Col.NumBlank, false, 60);
        GridBuilder.Add(Grid, "Перемикань/с", "CtxSwitchesPerSec", Col.NumBlank, false, 100);
        GridBuilder.Add(Grid, "Пріоритет", "Priority", visible: false);
        GridBuilder.Add(Grid, "Сеанс", "SessionId", Col.Num, false, 60);
        GridBuilder.Add(Grid, "Користувач", "User", width: 150);
        GridBuilder.Add(Grid, "Архітектура", "Arch", visible: false);
        GridBuilder.Add(Grid, "Цілісність", "Integrity", visible: false);
        GridBuilder.Add(Grid, "Підвищені права", "Elevated", visible: false);
        GridBuilder.Add(Grid, "Батьківський", "ParentName", visible: false);
        GridBuilder.Add(Grid, "Запущено", "StartTime", Col.Date, false);
        GridBuilder.Add(Grid, "Опис", "Description", width: 220);
        GridBuilder.Add(Grid, "Видавець", "Company", visible: false, width: 160);
        GridBuilder.Add(Grid, "Версія", "Version", visible: false);
        GridBuilder.Add(Grid, "Заголовок вікна", "WindowTitle", visible: false, width: 220);
        GridBuilder.Add(Grid, "Служби", "Services", visible: false, width: 200);
        GridBuilder.Add(Grid, "Шлях", "Path", visible: false, width: 300);
        GridBuilder.Add(Grid, "Командний рядок", "CommandLine", width: 400);
        UpdateSortGlyph();
    }

    private void BuildPriorityMenu()
    {
        foreach (var (title, cls) in ProcessActions.PriorityClasses)
        {
            var mi = new MenuItem { Header = title, Tag = cls };
            mi.Click += (_, _) =>
            {
                if (Sel is not { } p) return;
                if (cls == 0x100 && !Ui.Confirm("Пріоритет «Реального часу» може зробити систему нестабільною. Продовжити?")) return;
                Report(ProcessActions.SetPriority(p.Pid, cls));
            };
            MiPriority.Items.Add(mi);
        }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProcessesViewModel.Selected)) BuildInfo();
        else if (e.PropertyName == nameof(ProcessesViewModel.TreeMode)) UpdateSortGlyph();
    }

    // ───────── sorting: numeric columns sort descending on first click ─────────
    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (Vm == null) return;
        var col = e.Column;
        string path = col.SortMemberPath;
        var prop = typeof(ProcessItem).GetProperty(path);
        bool numeric = prop != null && prop.PropertyType != typeof(string);
        var current = Vm.CurrentSort;
        ListSortDirection dir;
        if (!Vm.TreeMode && current.PropertyName == path)
            dir = current.Direction == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        else
            dir = numeric ? ListSortDirection.Descending : ListSortDirection.Ascending;
        Vm.SortBy(path, dir);
        UpdateSortGlyph();
    }

    private void UpdateSortGlyph()
    {
        if (Vm == null) return;
        var s = Vm.CurrentSort;
        foreach (var c in Grid.Columns)
            c.SortDirection = !Vm.TreeMode && c.SortMemberPath == s.PropertyName ? s.Direction : null;
    }

    // ───────── details panel ─────────
    private void BuildInfo()
    {
        _info.Clear();
        var p = Sel;
        _infoFor = p;
        if (p == null) { InfoList.ItemsSource = null; return; }
        void A(string label, Func<ProcessItem, string> get) => _info.Add((new StatItem(label), get));
        A("Шлях", x => x.Path ?? "(недоступно)");
        A("Командний рядок", x => x.CommandLine ?? "(недоступно)");
        A("Видавець", x => x.Company ?? "—");
        A("Версія файлу", x => x.Version ?? "—");
        A("Користувач", x => x.User ?? "(недоступно — потрібні права адміністратора)");
        A("Батьківський процес", x => x.ParentName);
        A("Запущено", x => Fmt.Date(x.StartTime));
        A("Сеанс", x => x.SessionId.ToString());
        A("Архітектура", x => x.Arch);
        A("Рівень цілісності", x => x.Integrity ?? "—");
        A("Підвищені права", x => x.Elevated);
        A("Пріоритет", x => $"{x.Priority} ({x.BasePriority})");
        A("Час ЦП", x => Fmt.CpuTime(x.CpuTime));
        A("Потоки / дескриптори", x => $"{x.Threads} / {Fmt.Number(x.Handles)}");
        A("GDI / USER об'єкти", x => $"{x.GdiObjects} / {x.UserObjects}");
        A("Робочий набір (пік)", x => $"{Fmt.Bytes(x.WorkingSet)} ({Fmt.Bytes(x.PeakWorkingSet)})");
        A("Виділено (пік)", x => $"{Fmt.Bytes(x.PrivateBytes)} ({Fmt.Bytes(x.PeakPrivateBytes)})");
        A("Віртуальна пам'ять", x => Fmt.Bytes(x.VirtualSize));
        A("Пули: вивант. / невивант.", x => $"{Fmt.Bytes(x.PagedPool)} / {Fmt.Bytes(x.NonPagedPool)}");
        A("Помилок сторінок", x => $"{Fmt.Number(x.PageFaults)} (зараз {Fmt.Number(x.PageFaultsPerSec)}/с, жорстких {Fmt.Number(x.HardFaultsPerSec)}/с)");
        A("Прочитано / записано", x => $"{Fmt.Bytes(x.IoReadTotal)} / {Fmt.Bytes(x.IoWriteTotal)}");
        A("Перемикань контексту/с", x => Fmt.Number(x.CtxSwitchesPerSec));
        A("GPU / пам'ять GPU", x => $"{Fmt.Percent(x.Gpu, 1)} / {Fmt.Bytes(x.GpuDedicated)}");
        A("Вікно", x => string.IsNullOrEmpty(x.WindowTitle) ? "—" : x.WindowTitle);
        A("Служби", x => string.IsNullOrEmpty(x.Services) ? "—" : x.Services);
        RefreshInfo();
        InfoList.ItemsSource = _info.Select(i => i.item).ToList();
    }

    private void RefreshInfo()
    {
        if (_infoFor == null || !IsVisible) return;
        foreach (var (item, get) in _info) item.Value = get(_infoFor);
    }

    // ───────── actions ─────────
    private static void Report(string? error)
    {
        if (error != null) Ui.Error(error + (App.IsAdmin ? "" : "\n\nПорада: деякі дії потребують запуску TMan від імені адміністратора."));
    }

    private void OnKill(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } p) return;
        if (ProcessActions.IsCritical(p.Name) &&
            !Ui.Confirm($"«{p.Name}» — системний процес. Його завершення може призвести до збою Windows.\n\nВсе одно завершити?"))
            return;
        Report(ProcessActions.Kill(p.Pid));
    }

    private void OnKillTree(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } p || Vm == null) return;
        var all = Vm.Descendants(p);
        if (!Ui.Confirm($"Завершити «{p.Name}» ({p.Pid}) і всі дочірні процеси ({all.Count})?")) return;
        var errors = new List<string>();
        foreach (var c in Enumerable.Reverse(all))
            if (ProcessActions.Kill(c.Pid) is { } err) errors.Add($"{c.Name} ({c.Pid}): {err}");
        if (ProcessActions.Kill(p.Pid) is { } e2) errors.Add($"{p.Name} ({p.Pid}): {e2}");
        if (errors.Count > 0) Report(string.Join("\n", errors));
    }

    private void OnSuspend(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } p) return;
        if (ProcessActions.IsCritical(p.Name) && !Ui.Confirm($"Призупинення «{p.Name}» може «заморозити» систему. Продовжити?")) return;
        Report(ProcessActions.Suspend(p.Pid));
    }

    private void OnResume(object sender, RoutedEventArgs e)
    {
        if (Sel is { } p) Report(ProcessActions.Resume(p.Pid));
    }

    private void OnAffinity(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } p) return;
        var aff = ProcessActions.GetAffinity(p.Pid);
        if (aff == null) { Report("Не вдалося прочитати спорідненість процесу."); return; }
        var mask = Ui.AskAffinity(p.Name, aff.Value.process, Environment.ProcessorCount);
        if (mask != null) Report(ProcessActions.SetAffinity(p.Pid, mask.Value));
    }

    private void OnSwitchTo(object sender, RoutedEventArgs e)
    {
        if (Sel is { } p) ProcessActions.SwitchTo(p.MainWindow);
    }

    private void OnOpenLocation(object sender, RoutedEventArgs e) => ProcessActions.OpenFileLocation(Sel?.Path);
    private void OnProperties(object sender, RoutedEventArgs e) => ProcessActions.ShowFileProperties(Sel?.Path);

    private void OnGoServices(object sender, RoutedEventArgs e)
    {
        if (Sel is { } p) GoToServicesRequested?.Invoke(p.Pid);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } p) return;
        string text = (sender as MenuItem)?.Tag switch
        {
            "name" => p.Name,
            "pid" => p.Pid.ToString(),
            "path" => p.Path ?? "",
            "cmd" => p.CommandLine ?? "",
            _ => $"{p.Name} (PID {p.Pid})\n" + string.Join("\n", _info.Select(i => $"{i.item.Label}: {i.item.Value}"))
        };
        Ui.Copy(text);
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        var p = Sel;
        MiSwitch.Visibility = p?.MainWindow != IntPtr.Zero ? Visibility.Visible : Visibility.Collapsed;
        MiServices.Visibility = string.IsNullOrEmpty(p?.Services) ? Visibility.Collapsed : Visibility.Visible;
        foreach (MenuItem mi in MiPriority.Items)
            mi.IsChecked = p != null && (string)mi.Header == p.Priority;
    }

    private void OnGridKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            OnKill(sender, e);
            e.Handled = true;
        }
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Sel is { MainWindow: var h } && h != IntPtr.Zero) ProcessActions.SwitchTo(h);
    }
}
