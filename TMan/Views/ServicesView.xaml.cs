using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TMan.Core;
using TMan.ViewModels;

namespace TMan.Views;

public partial class ServicesView : UserControl
{
    public ServicesView()
    {
        InitializeComponent();
        GridBuilder.Add(Grid, "Ім'я", "Name", width: 190);
        GridBuilder.Add(Grid, "Відображуване ім'я", "DisplayName", width: 260);
        GridBuilder.Add(Grid, "PID", "PidText", width: 70);
        GridBuilder.Add(Grid, "Стан", "StateText", Col.Status, width: 110);
        GridBuilder.Add(Grid, "Тип запуску", "StartType", width: 190);
        GridBuilder.Add(Grid, "Обліковий запис", "Account", width: 190);
        GridBuilder.Add(Grid, "Група", "Group", width: 140);
        GridBuilder.Add(Grid, "Вид", "TypeText", visible: false, width: 130);
        GridBuilder.Add(Grid, "Опис", "Description", width: 320);
        GridBuilder.Add(Grid, "Залежить від", "Dependencies", visible: false, width: 200);
        GridBuilder.Add(Grid, "Залежні служби", "Dependents", visible: false, width: 200);
        GridBuilder.Add(Grid, "Шлях", "BinaryPath", visible: false, width: 400);
        GridBuilder.AttachColumnChooser(Grid);
        DataContextChanged += (_, _) =>
        {
            if (Vm != null) Vm.PropertyChanged += OnVmChanged;
        };
    }

    private ServicesViewModel? Vm => DataContext as ServicesViewModel;
    private ServiceItem? Sel => Vm?.Selected;

    /// <summary>Raised when the user wants to jump to the hosting process.</summary>
    public event Action<int>? GoToProcessRequested;

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    public void ShowPid(int pid)
    {
        if (Vm == null) return;
        Vm.StateFilter = 0;
        Vm.Filter = pid.ToString();
    }

    private void OnVmChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ServicesViewModel.Selected)) BuildInfo();
    }

    private void BuildInfo()
    {
        var p = Sel;
        if (p == null) { InfoList.ItemsSource = null; return; }
        var items = new List<StatItem>();
        void A(string l, string? v) => items.Add(new StatItem(l) { Value = string.IsNullOrWhiteSpace(v) ? "—" : v });
        A("Ім'я служби", p.Name);
        A("Стан", p.StateText + (p.Pid > 0 ? $" (PID {p.Pid})" : ""));
        A("Тип запуску", p.StartType);
        A("Обліковий запис", p.Account);
        A("Вид", p.TypeText);
        A("Група", p.Group);
        A("Виконуваний файл", p.BinaryPath);
        A("Залежить від", p.Dependencies);
        A("Залежні служби", p.Dependents);
        InfoList.ItemsSource = items;
    }

    private async Task Run(Func<ServiceItem, string?> action)
    {
        if (Sel is not { } s || Vm == null) return;
        var err = await Task.Run(() => action(s));
        if (err != null) Ui.Error(err + (App.IsAdmin ? "" : "\n\nКерування службами зазвичай потребує запуску TMan від імені адміністратора."));
        await Task.Delay(400);
        await Vm.RefreshAsync();
        BuildInfo();
    }

    private async void OnStart(object sender, RoutedEventArgs e) => await Run(s => ServiceManager.Start(s.Name));

    private async void OnStop(object sender, RoutedEventArgs e)
    {
        if (Sel is { Dependents.Length: > 0 } s &&
            !Ui.Confirm($"Від служби «{s.DisplayName}» залежать: {s.Dependents}.\nВони також можуть зупинитися. Продовжити?"))
            return;
        await Run(s => ServiceManager.Stop(s.Name));
    }

    private async void OnRestart(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } s || Vm == null) return;
        var err = await ServiceManager.RestartAsync(s.Name);
        if (err != null) Ui.Error(err + (App.IsAdmin ? "" : "\n\nКерування службами зазвичай потребує запуску TMan від імені адміністратора."));
        await Vm.RefreshAsync();
        BuildInfo();
    }

    private async void OnPause(object sender, RoutedEventArgs e) => await Run(s => ServiceManager.Pause(s.Name));
    private async void OnContinue(object sender, RoutedEventArgs e) => await Run(s => ServiceManager.Continue(s.Name));

    private async void OnStartType(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } s || Vm == null) return;
        var (type, delayed) = (sender as MenuItem)?.Tag switch
        {
            "auto" => (2u, false),
            "delayed" => (2u, true),
            "manual" => (3u, false),
            _ => (4u, false)
        };
        var err = await Task.Run(() => ServiceManager.SetStartType(s.Name, type, delayed));
        if (err != null) Ui.Error(err + (App.IsAdmin ? "" : "\n\nЗміна типу запуску потребує прав адміністратора."));
        await Vm.ReloadOneAsync(s);
        BuildInfo();
    }

    private void OnGoProcess(object sender, RoutedEventArgs e)
    {
        if (Sel is { Pid: > 0 } s) GoToProcessRequested?.Invoke(s.Pid);
    }

    private void OnOpenLocation(object sender, RoutedEventArgs e) => ProcessActions.OpenFileLocation(Sel?.ExecutablePath);
    private void OnCopyName(object sender, RoutedEventArgs e) => Ui.Copy(Sel?.Name);
    private void OnCopyPath(object sender, RoutedEventArgs e) => Ui.Copy(Sel?.BinaryPath);

    private void OnOpenMsc(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("services.msc") { UseShellExecute = true }); }
        catch (Exception ex) { Ui.Error(ex.Message); }
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        var s = Sel;
        MiPause.IsEnabled = s?.CanPause == true;
        MiContinue.IsEnabled = s?.CanContinue == true;
        MiGoProcess.IsEnabled = s?.Pid > 0;
    }
}
