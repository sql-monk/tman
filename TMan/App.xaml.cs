using System.Windows;
using System.Windows.Threading;

namespace TMan;

public partial class App : Application
{
    public static bool IsAdmin { get; } =
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // Self-test runs alongside a normal window; everything else is single-instance.
        bool selfTest = e.Args.Contains("--snap");
        // Installed copy: re-launch elevated through the scheduler task (no UAC prompt). "--no-elevate" opts out.
        // Never hand off twice: for a standard user the task itself runs non-elevated.
        bool mayHandOff = !IsAdmin && !e.Args.Contains("--no-elevate") && !Core.ElevatedLauncher.IsHandOff(e.Args);
        if (!selfTest)
        {
            if (!Core.SingleInstance.TryAcquire())
            {
                // A non-elevated process may not restore an elevated window (UIPI blocks ShowWindow):
                // let an elevated helper from the task do it; it lands in this same branch and activates.
                if (!mayHandOff || !Core.ElevatedLauncher.TryHandOff(e.Args))
                    Core.SingleInstance.ActivateExisting();
                Shutdown();
                return;
            }
            if (mayHandOff)
            {
                Core.SingleInstance.Release();
                if (Core.ElevatedLauncher.TryHandOff(e.Args))
                {
                    Shutdown();
                    return;
                }
                Core.SingleInstance.TryAcquire();
            }
        }

        var window = new MainWindow(e.Args);
        window.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "TMan — помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
