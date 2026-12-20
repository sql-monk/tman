using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TMan.Views;

public static class Ui
{
    public static void Error(string message, string title = "TMan") =>
        MessageBox.Show(Application.Current.MainWindow!, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static bool Confirm(string message, string title = "TMan") =>
        MessageBox.Show(Application.Current.MainWindow!, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); } catch { /* clipboard busy */ }
    }

    /// <summary>Simple checkbox dialog for CPU affinity.</summary>
    public static ulong? AskAffinity(string processName, ulong current, int cpuCount)
    {
        var win = new Window
        {
            Title = $"Спорідненість процесора — {processName}",
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow,
            ShowInTaskbar = false,
        };
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "На яких логічних процесорах дозволено виконувати процес:", Margin = new Thickness(0, 0, 0, 10) });
        var grid = new UniformGrid { Columns = Math.Min(8, Math.Max(2, cpuCount / 2)) };
        var boxes = new List<CheckBox>();
        for (int i = 0; i < Math.Min(cpuCount, 64); i++)
        {
            var cb = new CheckBox { Content = $"ЦП {i}", IsChecked = (current & (1UL << i)) != 0, Margin = new Thickness(0, 2, 12, 2) };
            boxes.Add(cb);
            grid.Children.Add(cb);
        }
        root.Children.Add(grid);
        var all = new CheckBox { Content = "<Усі процесори>", Margin = new Thickness(0, 10, 0, 0), IsChecked = boxes.All(b => b.IsChecked == true) };
        all.Click += (_, _) => boxes.ForEach(b => b.IsChecked = all.IsChecked);
        root.Children.Add(all);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Скасувати", IsCancel = true, MinWidth = 90 };
        ok.Click += (_, _) => win.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        win.Content = root;
        if (win.ShowDialog() != true) return null;
        ulong mask = 0;
        for (int i = 0; i < boxes.Count; i++)
            if (boxes[i].IsChecked == true) mask |= 1UL << i;
        return mask == 0 ? null : mask;
    }
}
