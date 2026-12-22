using System.Diagnostics;

namespace TMan.Core;

/// <summary>
/// Startup timings: "TMan.exe --trace &lt;file&gt;" opens the window off-screen, appends one line of
/// "step=milliseconds since process creation" to the file and exits after the first full sample.
/// </summary>
internal static class StartupTrace
{
    private static string? _file;
    private static DateTime _start;
    private static readonly List<string> Marks = [];

    public static bool Enabled => _file != null;

    public static void Init(string[] args)
    {
        int i = Array.IndexOf(args, "--trace");
        if (i < 0 || i + 1 >= args.Length) return;
        _file = args[i + 1];
        using var self = Process.GetCurrentProcess();
        _start = self.StartTime;
        Mark("main");
    }

    public static void Mark(string step)
    {
        if (_file == null) return;
        double ms = (DateTime.Now - _start).TotalMilliseconds;
        lock (Marks) Marks.Add($"{step}={ms:F0}");
    }

    public static void Finish()
    {
        if (_file == null) return;
        lock (Marks) File.AppendAllText(_file, string.Join(" ", Marks) + "\n");
    }
}
