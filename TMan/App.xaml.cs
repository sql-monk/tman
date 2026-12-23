using System.Windows;
using System.Windows.Threading;

namespace TMan;

public partial class App : Application
{
    public static bool IsAdmin => Core.Privileges.IsAdmin;

    /// <summary>Creates and shows the main window; called by <see cref="Program"/> before Run().</summary>
    internal void Start(string[] args, Core.WarmStart warm)
    {
        DispatcherUnhandledException += OnUnhandled;
        SessionEnding += (_, _) => (MainWindow as MainWindow)?.AllowClose();
        bool selfTest = Core.StartupTrace.Enabled || args.Contains("--snap");
        Core.Settings.Enabled = !selfTest;
        var window = new MainWindow(args, warm);
        Core.StartupTrace.Mark("ctor");
        if (selfTest) // self-tests stay out of the user's way
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.ShowActivated = window.ShowInTaskbar = false;
            window.ContentRendered += (_, _) => Core.StartupTrace.Mark("rendered");
        }
        else window.EnableResident(args);
        window.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "TMan — помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
