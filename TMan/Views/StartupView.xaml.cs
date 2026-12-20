using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TMan.Core;
using TMan.ViewModels;

namespace TMan.Views;

public partial class StartupView : UserControl
{
    public StartupView()
    {
        InitializeComponent();
        Grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Ім'я",
            CellTemplate = (DataTemplate)Resources["NameCell"],
            SortMemberPath = nameof(StartupItem.Name),
            Width = new DataGridLength(230),
        });
        GridBuilder.Add(Grid, "Стан", "StatusText", Col.Status, width: 150);
        GridBuilder.Add(Grid, "Запущено", "RunningText", width: 80);
        GridBuilder.Add(Grid, "Видавець", "Publisher", width: 180);
        GridBuilder.Add(Grid, "Джерело", "Source", width: 160);
        GridBuilder.Add(Grid, "Для кого / тригер", "Scope", width: 170);
        GridBuilder.Add(Grid, "Файл існує", "FileExistsText", Col.Status, false, 110);
        GridBuilder.Add(Grid, "Опис", "Description", visible: false, width: 200);
        GridBuilder.Add(Grid, "Версія", "Version", visible: false);
        GridBuilder.Add(Grid, "Розташування", "Location", visible: false, width: 300);
        GridBuilder.Add(Grid, "Команда", "Command", width: 500);
        GridBuilder.AttachColumnChooser(Grid);
        DataContextChanged += (_, _) =>
        {
            if (Vm != null) Vm.PropertyChanged += OnVmChanged;
        };
    }

    private StartupViewModel? Vm => DataContext as StartupViewModel;
    private StartupItem? Sel => Vm?.Selected;

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    private void OnVmChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StartupViewModel.Selected)) BuildInfo();
    }

    private void BuildInfo()
    {
        var p = Sel;
        if (p == null) { InfoList.ItemsSource = null; return; }
        var items = new List<StatItem>();
        void A(string l, string? v) { if (!string.IsNullOrWhiteSpace(v)) items.Add(new StatItem(l) { Value = v }); }
        A("Стан", p.StatusText);
        A("Запущено зараз", p.Running ? "Так" : "Ні");
        A("Команда", p.Command);
        A("Файл", p.FilePath + (p.FileExists ? "" : "  — НЕ ЗНАЙДЕНО"));
        A("Видавець", p.Publisher);
        A("Версія", p.Version);
        A("Джерело", p.Source);
        A("Розташування", p.Location);
        A("Для кого / тригер", p.Scope);
        if (!p.CanToggle) A("Примітка", "Цей тип запису не можна вимкнути — лише видалити.");
        InfoList.ItemsSource = items;
    }

    private void Toggle(bool enable)
    {
        if (Sel is not { } p || Vm == null) return;
        if (Vm.Toggle(p, enable) is { } err) Ui.Error(err);
        BuildInfo();
    }

    private void OnEnable(object sender, RoutedEventArgs e) => Toggle(true);
    private void OnDisable(object sender, RoutedEventArgs e) => Toggle(false);
    private void OnOpenLocation(object sender, RoutedEventArgs e) => ProcessActions.OpenFileLocation(Sel?.Raw.ShortcutFile ?? Sel?.FilePath);
    private void OnProperties(object sender, RoutedEventArgs e) => ProcessActions.ShowFileProperties(Sel?.FilePath);
    private void OnCopyCommand(object sender, RoutedEventArgs e) => Ui.Copy(Sel?.Command);

    public async void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.RefreshAsync();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Sel is not { } p || Vm == null) return;
        if (!Ui.Confirm($"Видалити запис автозапуску «{p.Name}»?\n\n{p.Location}\n{p.Command}\n\nЦю дію не можна скасувати (на відміну від «Вимкнути»).")) return;
        if (Vm.Delete(p) is { } err) Ui.Error(err);
    }

    private void OnRegedit(object sender, RoutedEventArgs e)
    {
        if (Sel?.Raw is not { } r) return;
        string? key = r.Kind switch
        {
            StartupKind.Registry or StartupKind.RunOnce or StartupKind.Policy =>
                (r.Hive == RegistryHive.CurrentUser ? @"HKEY_CURRENT_USER\" : @"HKEY_LOCAL_MACHINE\") +
                (r.View == RegistryView.Registry32 ? r.RegKey!.Replace(@"Software\", @"Software\WOW6432Node\") : r.RegKey),
            StartupKind.Folder or StartupKind.Task when r.ApprovedKey != null =>
                (r.ApprovedHive == RegistryHive.CurrentUser ? @"HKEY_CURRENT_USER\" : @"HKEY_LOCAL_MACHINE\") + r.ApprovedKey,
            _ => null
        };
        if (key == null) { Ui.Error("Цей запис не зберігається в реєстрі."); return; }
        try
        {
            Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit", "LastKey", "Computer\\" + key);
            Process.Start(new ProcessStartInfo("regedit.exe", "-m") { UseShellExecute = true });
        }
        catch (Exception ex) { Ui.Error(ex.Message); }
    }
}
