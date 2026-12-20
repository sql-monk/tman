using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TTop;

public enum InputKind { Key, Mouse, Resize }

public readonly record struct InputEvent(
    InputKind Kind,
    ConsoleKey Key = 0,
    char Char = '\0',
    bool Ctrl = false,
    bool Alt = false,
    bool Shift = false,
    int X = 0,
    int Y = 0,
    MouseAction Mouse = MouseAction.None);

public enum MouseAction { None, LeftDown, DoubleClick, RightDown, WheelUp, WheelDown }

/// <summary>
/// Raw Win32 console: VT output into the alternate screen, keyboard/mouse/resize records from ReadConsoleInputW.
/// Everything is put back on Dispose (also on Ctrl+C or a crash).
/// </summary>
public sealed class Terminal : IDisposable
{
    private const int STD_INPUT_HANDLE = -10, STD_OUTPUT_HANDLE = -11;
    private const uint ENABLE_PROCESSED_OUTPUT = 0x1, ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x4, DISABLE_NEWLINE_AUTO_RETURN = 0x8;
    private const uint ENABLE_WINDOW_INPUT = 0x8, ENABLE_MOUSE_INPUT = 0x10, ENABLE_EXTENDED_FLAGS = 0x80;

    private readonly IntPtr _in, _out;
    private readonly uint _inMode, _outMode;
    private readonly uint _outCp;
    private readonly Stream _stdout;
    private readonly INPUT_RECORD[] _records = new INPUT_RECORD[64];
    private bool _restored;
    private int _lastClickX = -1, _lastClickY = -1;
    private long _lastClickTicks;

    public WaitHandle InputHandle { get; }
    public bool Mouse { get; }

    public Terminal(bool mouse)
    {
        _in = GetStdHandle(STD_INPUT_HANDLE);
        _out = GetStdHandle(STD_OUTPUT_HANDLE);
        if (!GetConsoleMode(_in, out _inMode) || !GetConsoleMode(_out, out _outMode))
            throw new InvalidOperationException("ttop потребує інтерактивної консолі (stdin/stdout не перенаправлені).");
        _outCp = GetConsoleOutputCP();
        Mouse = mouse;

        SetConsoleOutputCP(65001);
        SetConsoleMode(_out, ENABLE_PROCESSED_OUTPUT | ENABLE_VIRTUAL_TERMINAL_PROCESSING | DISABLE_NEWLINE_AUTO_RETURN);
        // No PROCESSED_INPUT: Ctrl+C arrives as a key. EXTENDED_FLAGS without QUICK_EDIT: clicks go to us, not to selection.
        uint inMode = ENABLE_WINDOW_INPUT | ENABLE_EXTENDED_FLAGS | (mouse ? ENABLE_MOUSE_INPUT : 0);
        SetConsoleMode(_in, inMode);
        FlushConsoleInputBuffer(_in);

        _stdout = Console.OpenStandardOutput();
        InputHandle = new ConsoleWaitHandle(_in);

        // alt screen, hide cursor, no autowrap
        Write("\x1b[?1049h\x1b[?25l\x1b[?7l\x1b[0m\x1b[2J");
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Restore();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Restore();
    }

    public (int W, int H) Size
    {
        get
        {
            if (GetConsoleScreenBufferInfo(_out, out var info))
                return (info.srWindow.Right - info.srWindow.Left + 1, info.srWindow.Bottom - info.srWindow.Top + 1);
            return (Console.WindowWidth, Console.WindowHeight);
        }
    }

    public void Write(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        _stdout.Write(bytes, 0, bytes.Length);
        _stdout.Flush();
    }

    /// <summary>Reads everything that is queued right now (never blocks).</summary>
    public List<InputEvent> ReadAvailable()
    {
        var list = new List<InputEvent>();
        while (GetNumberOfConsoleInputEvents(_in, out int n) && n > 0)
        {
            if (!ReadConsoleInputW(_in, _records, Math.Min(n, _records.Length), out int read) || read == 0) break;
            for (int i = 0; i < read; i++) Translate(ref _records[i], list);
        }
        return list;
    }

    private void Translate(ref INPUT_RECORD r, List<InputEvent> list)
    {
        switch (r.EventType)
        {
            case 1: // KEY_EVENT
            {
                var k = r.Key;
                if (k.bKeyDown == 0) return;
                var vk = (ConsoleKey)k.wVirtualKeyCode;
                // bare modifier keys
                if (k.wVirtualKeyCode is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0x14 or 0x90 or 0x91) return;
                uint st = k.dwControlKeyState;
                bool ctrl = (st & 0x0C) != 0, alt = (st & 0x03) != 0, shift = (st & 0x10) != 0;
                // AltGr = Ctrl+Alt with a printable character: treat as text
                if (ctrl && alt && k.UnicodeChar >= 0x20) { ctrl = alt = false; }
                int repeat = Math.Max((int)k.wRepeatCount, 1);
                for (int i = 0; i < Math.Min(repeat, 8); i++)
                    list.Add(new InputEvent(InputKind.Key, vk, (char)k.UnicodeChar, ctrl, alt, shift));
                break;
            }
            case 2: // MOUSE_EVENT
            {
                var m = r.Mouse;
                int x = m.X, y = m.Y - TopOffset();
                if (m.dwEventFlags == 0x4) // MOUSE_WHEELED
                {
                    short delta = (short)(m.dwButtonState >> 16);
                    list.Add(new InputEvent(InputKind.Mouse, X: x, Y: y, Mouse: delta > 0 ? MouseAction.WheelUp : MouseAction.WheelDown));
                }
                else if (m.dwEventFlags is 0 or 0x2)
                {
                    if ((m.dwButtonState & 1) != 0)
                    {
                        long now = Environment.TickCount64;
                        bool dbl = m.dwEventFlags == 0x2 ||
                                   (x == _lastClickX && y == _lastClickY && now - _lastClickTicks < 400);
                        _lastClickX = x; _lastClickY = y; _lastClickTicks = dbl ? 0 : now;
                        list.Add(new InputEvent(InputKind.Mouse, X: x, Y: y, Mouse: dbl ? MouseAction.DoubleClick : MouseAction.LeftDown));
                    }
                    else if ((m.dwButtonState & 2) != 0)
                        list.Add(new InputEvent(InputKind.Mouse, X: x, Y: y, Mouse: MouseAction.RightDown));
                }
                break;
            }
            case 4: // WINDOW_BUFFER_SIZE_EVENT
                list.Add(new InputEvent(InputKind.Resize));
                break;
        }
    }

    /// <summary>Classic conhost reports mouse rows in buffer coordinates; the viewport may be scrolled.</summary>
    private int TopOffset() => GetConsoleScreenBufferInfo(_out, out var info) ? info.srWindow.Top : 0;

    private void Restore()
    {
        if (_restored) return;
        _restored = true;
        try { Write("\x1b[0m\x1b[?7h\x1b[?25h\x1b[?1049l"); } catch { /* console gone */ }
        SetConsoleMode(_in, _inMode);
        SetConsoleMode(_out, _outMode);
        SetConsoleOutputCP(_outCp);
    }

    public void Dispose() => Restore();

    private sealed class ConsoleWaitHandle : WaitHandle
    {
        public ConsoleWaitHandle(IntPtr h) => SafeWaitHandle = new SafeWaitHandle(h, ownsHandle: false);
    }

    // ───────────── interop ─────────────
    [StructLayout(LayoutKind.Sequential)]
    private struct KEY_EVENT_RECORD
    {
        public int bKeyDown;
        public ushort wRepeatCount, wVirtualKeyCode, wVirtualScanCode, UnicodeChar;
        public uint dwControlKeyState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSE_EVENT_RECORD
    {
        public short X, Y;
        public uint dwButtonState, dwControlKeyState, dwEventFlags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct INPUT_RECORD
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public KEY_EVENT_RECORD Key;
        [FieldOffset(4)] public MOUSE_EVENT_RECORD Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SMALL_RECT { public short Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CONSOLE_SCREEN_BUFFER_INFO
    {
        public short dwSizeX, dwSizeY, dwCursorX, dwCursorY;
        public ushort wAttributes;
        public SMALL_RECT srWindow;
        public short dwMaxX, dwMaxY;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr h, out uint mode);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleMode(IntPtr h, uint mode);
    [DllImport("kernel32.dll")] private static extern uint GetConsoleOutputCP();
    [DllImport("kernel32.dll")] private static extern bool SetConsoleOutputCP(uint cp);
    [DllImport("kernel32.dll")] private static extern bool FlushConsoleInputBuffer(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GetNumberOfConsoleInputEvents(IntPtr h, out int n);
    [DllImport("kernel32.dll")] private static extern bool ReadConsoleInputW(IntPtr h, [Out] INPUT_RECORD[] buf, int len, out int read);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleScreenBufferInfo(IntPtr h, out CONSOLE_SCREEN_BUFFER_INFO info);
}
