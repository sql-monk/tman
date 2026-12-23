using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TMan.Core;

/// <summary>
/// Background mode: TMan starts hidden at logon ("--background"), closing the window only hides it, and
/// Ctrl+Shift+Esc shows the ready window. The next TMan.exe finds the running one by a hidden signal window and
/// posts it a message, which also works from a non-elevated process to an elevated one.
/// </summary>
internal sealed class Resident : IDisposable
{
    public const string BackgroundArg = "--background";

    /// <summary>tools\install.ps1 puts this file next to TMan.exe to turn background mode on.</summary>
    private const string Marker = "TMan.background";

    private const int WM_CONTEXTMENU_UP = 0x0205, WM_LBUTTONUP = 0x0202, TrayMessage = 0x8000 + 1;
    private const int CmdOpen = 1, CmdExit = 2;

    private static readonly uint ShowMessage = RegisterWindowMessageW("TMan.Show");
    private static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private static readonly string WindowName = "TMan.Signal." + SingleInstance.Id;

    private readonly HwndSource _source;
    private readonly bool _tray;
    private readonly IntPtr _icon;

    /// <summary>Asked to show the window; the argument is true for the Startup tab.</summary>
    public event Action<bool>? ShowRequested;
    public event Action? ExitRequested;

    public static bool IsBackgroundStart(string[] args) => args.Contains(BackgroundArg);

    public static bool IsEnabled(string[] args) =>
        IsBackgroundStart(args) || File.Exists(Path.Combine(AppContext.BaseDirectory, Marker));

    /// <summary>Shows the window of the running instance. False when there is none (or it is still starting).</summary>
    public static bool SignalExisting(string[] args)
    {
        IntPtr h = FindWindowW(null, WindowName);
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out int pid);
        AllowSetForegroundWindow(pid); // we own the foreground (user's keypress): pass that right on
        return PostMessageW(h, ShowMessage, ElevatedLauncher.WantsStartupTab(args) ? 1 : 0, 0);
    }

    public Resident(bool tray)
    {
        _tray = tray;
        // A hidden top-level window, not a message-only one: those do not get the TaskbarCreated broadcast.
        _source = new HwndSource(new HwndSourceParameters(WindowName)
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = 0x80,               // WS_EX_TOOLWINDOW
            Width = 0, Height = 0
        });
        _source.AddHook(Hook);
        // Explorer and a second TMan.exe run non-elevated; let exactly these messages through to an elevated window.
        foreach (uint m in new[] { ShowMessage, TaskbarCreated, (uint)TrayMessage })
            ChangeWindowMessageFilterEx(_source.Handle, m, 1 /* MSGFLT_ALLOW */, IntPtr.Zero);
        if (!tray) return;
        ExtractIconExW(Environment.ProcessPath!, 0, IntPtr.Zero, out _icon, 1);
        AddIcon();
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == ShowMessage)
        {
            handled = true;
            ShowRequested?.Invoke(wParam == 1);
        }
        else if ((uint)msg == TaskbarCreated)
        {
            if (_tray) AddIcon(); // Explorer has (re)started, possibly after us at logon
        }
        else if (msg == TrayMessage)
        {
            handled = true;
            if ((int)lParam == WM_LBUTTONUP) ShowRequested?.Invoke(false);
            else if ((int)lParam == WM_CONTEXTMENU_UP) ShowMenu();
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        AppendMenuW(menu, 0, CmdOpen, "Відкрити TMan");
        AppendMenuW(menu, 0, CmdExit, "Вийти");
        SetMenuDefaultItem(menu, CmdOpen, 0);
        GetCursorPos(out var pt);
        SetForegroundWindow(_source.Handle); // otherwise a click elsewhere does not close the menu
        int cmd = TrackPopupMenu(menu, 0x0100 | 0x0002 /* RETURNCMD | RIGHTBUTTON */, pt.X, pt.Y, 0, _source.Handle, IntPtr.Zero);
        DestroyMenu(menu);
        if (cmd == CmdOpen) ShowRequested?.Invoke(false);
        else if (cmd == CmdExit) ExitRequested?.Invoke();
    }

    private NOTIFYICONDATA IconData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _source.Handle, uID = 1,
        uFlags = 1 | 2 | 4 /* MESSAGE | ICON | TIP */, uCallbackMessage = TrayMessage, hIcon = _icon,
        szTip = "TMan — диспетчер завдань", szInfo = "", szInfoTitle = ""
    };

    private void AddIcon()
    {
        var d = IconData();
        Shell_NotifyIconW(0 /* NIM_ADD */, ref d);
    }

    public void Dispose()
    {
        if (_source.IsDisposed) return;
        if (_tray)
        {
            var d = IconData();
            Shell_NotifyIconW(2 /* NIM_DELETE */, ref d);
            if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        }
        _source.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    private struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string? cls, string name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr info);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, IntPtr id, string text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPos);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int r, IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string file, int index, IntPtr large, out IntPtr small, uint count);
}
