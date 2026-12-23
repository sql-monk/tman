using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace TMan.Core;

/// <summary>
/// One window per executable copy, like the stock Task Manager: a second launch (Ctrl+Shift+Esc pressed again)
/// brings the running window to the front and exits. Each copy (installed / dev build) has its own lock.
/// </summary>
internal static class SingleInstance
{
    private static readonly string ExePath = Environment.ProcessPath ?? "TMan";
    /// <summary>Identifies this executable copy.</summary>
    public static readonly string Id = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(ExePath.ToUpperInvariant())), 0, 8);
    private static readonly string Name = @"Local\TMan." + Id;
    private static Mutex? _mutex;

    public static bool TryAcquire()
    {
        if (_mutex != null) return true;
        try
        {
            var m = new Mutex(false, Name, out bool created);
            if (created) { _mutex = m; return true; }
            m.Dispose();
            return false;
        }
        catch (UnauthorizedAccessException) { return false; } // held by an elevated instance
    }

    /// <summary>Let a replacement process (e.g. the elevated restart) take the lock.</summary>
    public static void Release()
    {
        _mutex?.Dispose();
        _mutex = null;
    }

    public static bool ActivateExisting()
    {
        int self = Environment.ProcessId;
        string? myPath = ProcessCollector.ImagePathById(self);
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExePath)))
        {
            using (p)
            {
                if (p.Id == self) continue;
                if (myPath != null && !string.Equals(ProcessCollector.ImagePathById(p.Id), myPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                IntPtr h = p.MainWindowHandle;
                if (h == IntPtr.Zero) continue;
                ProcessActions.SwitchTo(h);
                return true;
            }
        }
        return false;
    }
}
