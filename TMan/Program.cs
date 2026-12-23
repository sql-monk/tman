using System.Runtime.CompilerServices;
using TMan.Core;

namespace TMan;

/// <summary>
/// Entry point. Everything that can end without a window (hand-off to the elevated task, activating the running
/// instance) happens here, before any WPF assembly is loaded: with the task installed, every Ctrl+Shift+Esc
/// starts TMan.exe twice, and the first process must be as cheap as possible.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        StartupTrace.Init(args);

        // Self-tests run alongside a normal window; everything else is single-instance.
        if (!args.Contains("--snap") && !StartupTrace.Enabled && !ClaimInstance(args)) return;

        var warm = new WarmStart(); // collectors run on other cores while WPF loads
        RunApp(args, warm);
    }

    /// <summary>False when another process (the elevated copy or the running instance) takes over.</summary>
    private static bool ClaimInstance(string[] args)
    {
        // Started hidden at logon: never hands off (its own task sets the rights) and never shows a running window.
        if (Resident.IsBackgroundStart(args)) return SingleInstance.TryAcquire();
        if (Resident.SignalExisting(args)) return false;

        // Installed copy: re-launch elevated through the scheduler task (no UAC prompt). "--no-elevate" opts out.
        // Never hand off twice: for a standard user the task itself runs non-elevated.
        bool mayHandOff = !args.Contains("--no-elevate") && !ElevatedLauncher.IsHandOff(args) && !Privileges.IsAdmin;
        if (!SingleInstance.TryAcquire())
        {
            // A non-elevated process may not restore an elevated window (UIPI blocks ShowWindow):
            // let an elevated helper from the task do it; it lands in this same branch and activates.
            if (mayHandOff && ElevatedLauncher.TryHandOff(args)) return false;
            // Somebody holds the lock but has no signal window yet: it is still starting (e.g. right after logon).
            for (int i = 0; i < 100; i++)
            {
                if (Resident.SignalExisting(args)) return false;
                Thread.Sleep(50);
            }
            SingleInstance.ActivateExisting();
            return false;
        }
        if (mayHandOff)
        {
            SingleInstance.Release();
            if (ElevatedLauncher.TryHandOff(args)) return false;
            SingleInstance.TryAcquire();
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // keeps WPF out of Main's own JIT/type loading
    private static void RunApp(string[] args, WarmStart warm)
    {
        var app = new App();
        app.InitializeComponent();
        StartupTrace.Mark("app");
        app.Start(args, warm);
        app.Run();
    }
}
