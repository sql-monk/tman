using System.Reflection;
using System.Runtime.InteropServices;

namespace TMan.Core;

/// <summary>
/// Elevation without a UAC prompt. tools\install.ps1 registers a Task Scheduler task that runs the installed
/// TMan.exe with the highest privileges of the current user. A non-elevated launch of that same exe
/// (Ctrl+Shift+Esc via the IFEO hook, the Start menu, "run as admin" button) starts the task and exits.
/// Launching the stock Task Manager works the same way: it is auto-elevated, a third-party app cannot be.
/// </summary>
internal static class ElevatedLauncher
{
    public const string TaskName = "TMan elevated";
    /// <summary>The task's single argument ($(Arg0)): marks a hand-off, optionally asking for the Startup tab.</summary>
    public const string Arg = "--task", StartupArg = "--task-startup";

    public static bool IsHandOff(string[] args) => args.Any(a => a is Arg or StartupArg);
    /// <summary>"/startup" is what Windows itself passes to Task Manager for its Startup page.</summary>
    public static bool WantsStartupTab(IEnumerable<string> args) =>
        args.Any(a => a == StartupArg || a.Equals("/startup", StringComparison.OrdinalIgnoreCase));

    private const int ASFW_ANY = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    // Plain IDispatch calls. C# "dynamic" would load and JIT the whole runtime binder here, on every launch.
    private static object? Call(object o, string method, params object[] args) =>
        o.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, o, args);

    private static object? Get(object o, string property, params object[] args) =>
        o.GetType().InvokeMember(property, BindingFlags.GetProperty, null, o, args);

    /// <summary>Runs the elevated task if it is installed for this very exe. False → start normally.</summary>
    public static bool TryHandOff(IEnumerable<string> args)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return false;
            object svc = Activator.CreateInstance(type)!;
            Call(svc, "Connect");
            object task = Call(Call(svc, "GetFolder", @"\")!, "GetTask", TaskName)!;
            if (!(bool)Get(task, "Enabled")!) return false;

            object actions = Get(Get(task, "Definition")!, "Actions")!;
            if ((int)Get(actions, "Count")! < 1) return false;
            string target = ((string)Get(Get(actions, "Item", 1)!, "Path")!).Trim().Trim('"');
            if (!string.Equals(Path.GetFullPath(target), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return false; // task belongs to another copy (e.g. this is a dev build)

            // We were started by the user's keypress and own the foreground; let the elevated window take it.
            AllowSetForegroundWindow(ASFW_ANY);
            string arg = WantsStartupTab(args) ? StartupArg : Arg;
            Call(task, "Run", arg);
            return true;
        }
        catch (Exception) { return false; } // no task / no access: fall back to a normal start
    }
}
