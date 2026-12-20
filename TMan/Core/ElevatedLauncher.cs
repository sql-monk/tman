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
    private const int ASFW_ANY = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Runs the elevated task if it is installed for this very exe. False → start normally.</summary>
    public static bool TryHandOff(IEnumerable<string> args)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return false;
            dynamic svc = Activator.CreateInstance(type)!;
            svc.Connect();
            dynamic task = svc.GetFolder(@"\").GetTask(TaskName);
            if (!(bool)task.Enabled) return false;

            dynamic actions = task.Definition.Actions;
            if ((int)actions.Count < 1) return false;
            string target = ((string)actions[1].Path).Trim().Trim('"');
            if (!string.Equals(Path.GetFullPath(target), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return false; // task belongs to another copy (e.g. this is a dev build)

            // We were started by the user's keypress and own the foreground; let the elevated window take it.
            AllowSetForegroundWindow(ASFW_ANY);
            string arg = args.Any(a => a.Equals("/startup", StringComparison.OrdinalIgnoreCase)) ? StartupArg : Arg;
            task.Run(arg);
            return true;
        }
        catch (Exception) { return false; } // no task / no access: fall back to a normal start
    }
}
