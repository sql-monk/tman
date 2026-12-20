using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static TMan.Native.NativeMethods;

namespace TMan.Core;

/// <summary>Actions on processes. Each returns null on success or an error message.</summary>
public static class ProcessActions
{
    public static readonly (string Name, uint Class)[] PriorityClasses =
    [
        ("Реального часу", 0x100),
        ("Високий", 0x80),
        ("Вище звичайного", 0x8000),
        ("Звичайний", 0x20),
        ("Нижче звичайного", 0x4000),
        ("Низький", 0x40),
    ];

    private static string LastError() => new Win32Exception(Marshal.GetLastWin32Error()).Message;

    private static string? WithHandle(int pid, uint access, Func<IntPtr, string?> action)
    {
        IntPtr h = OpenProcess(access, false, pid);
        if (h == IntPtr.Zero) return LastError();
        try { return action(h); }
        finally { CloseHandle(h); }
    }

    public static string? Kill(int pid) =>
        WithHandle(pid, PROCESS_TERMINATE, h => TerminateProcess(h, 1) ? null : LastError());

    public static string? Suspend(int pid) =>
        WithHandle(pid, PROCESS_SUSPEND_RESUME, h => NtStatus(NtSuspendProcess(h)));

    public static string? Resume(int pid) =>
        WithHandle(pid, PROCESS_SUSPEND_RESUME, h => NtStatus(NtResumeProcess(h)));

    public static string? SetPriority(int pid, uint priorityClass) =>
        WithHandle(pid, PROCESS_SET_INFORMATION, h => SetPriorityClass(h, priorityClass) ? null : LastError());

    public static (ulong process, ulong system)? GetAffinity(int pid)
    {
        (ulong, ulong)? result = null;
        WithHandle(pid, PROCESS_QUERY_LIMITED_INFORMATION, h =>
        {
            if (GetProcessAffinityMask(h, out var pm, out var sm)) result = ((ulong)pm, (ulong)sm);
            return null;
        });
        return result;
    }

    public static string? SetAffinity(int pid, ulong mask) =>
        WithHandle(pid, PROCESS_SET_INFORMATION, h => SetProcessAffinityMask(h, (UIntPtr)mask) ? null : LastError());

    private static string? NtStatus(int status) =>
        status == 0 ? null : new Win32Exception(RtlNtStatusToDosError(status)).Message;

    public static void OpenFileLocation(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (File.Exists(path) || Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    public static void ShowFileProperties(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_INVOKEIDLIST,
            lpVerb = "properties",
            lpFile = path,
            nShow = 1
        };
        ShellExecuteExW(ref info);
    }

    public static void SwitchTo(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (SetForegroundWindow(hwnd)) return;
        // Foreground lock: only the process that got the last input may switch windows. A zero-length mouse
        // event makes us that process (same workaround as PowerToys), then the switch is allowed.
        var input = new INPUT { type = 0 /* INPUT_MOUSE */ };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
        SetForegroundWindow(hwnd);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT // 40 bytes on x64: the union is 8-aligned
    {
        public int type;
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    /// <summary>Critical system processes: killing them crashes Windows.</summary>
    public static bool IsCritical(string name) => name.ToLowerInvariant() is
        "system" or "smss.exe" or "csrss.exe" or "wininit.exe" or "services.exe" or "lsass.exe" or "winlogon.exe"
        or "registry" or "secure system" or "memory compression" or "dwm.exe" or "svchost.exe" or "fontdrvhost.exe" or "lsaiso.exe";
}
