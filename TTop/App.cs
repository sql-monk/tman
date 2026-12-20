using System.Security.Principal;
using TMan.Core;
using static TTop.Columns;

namespace TTop;

public sealed class Options
{
    public int IntervalMs = 1500;
    public bool Tree;
    public ColId Sort = ColId.Cpu;
    public bool? SortDesc;
    public string? User;          // "" = current user
    public HashSet<int>? Pids;
    public string Filter = "";
    public bool Mouse = true;
    public (int W, int H)? Dump;
    public bool DumpPlain;
    public List<InputEvent>? DumpKeys;
}

public sealed class Row
{
    public required ProcSample P;
    public string Prefix = "";
    public bool HasChildren, Collapsed;
    public int Depth;
    public ProcKey? Parent;
}

internal enum Mode { Normal, Search, Filter, Confirm, Help, Details, Menu }

internal sealed class Menu
{
    public required string Title;
    public required List<(string Label, Action? Run)> Items;
    public int Index;
    public int AnchorX = -1, AnchorY = -1;
}

/// <summary>State, input handling and actions. Drawing lives in App.Draw.cs.</summary>
public sealed partial class App
{
    private readonly Screen _scr = new();
    private Frame? _frame;
    private List<Row> _rows = [];
    private ProcKey? _sel;
    private int _selIndex, _top, _page = 10;

    private ColId _sort;
    private bool _desc, _tree, _showGraphs = true, _showCores = true, _paused;
    private CmdMode _cmd = CmdMode.NameArgs;
    private string _filter, _search = "";
    private string? _onlyUser;
    private readonly HashSet<int>? _pids;
    private readonly HashSet<ProcKey> _tagged = new(), _collapsed = new();

    private Mode _mode = Mode.Normal;
    private Menu? _menu;
    private string _confirmText = "", _confirmHint = "";
    private Action<char>? _confirm;
    private ProcKey? _detailsKey;
    private ProcSample? _detailsLast;
    private int _popupScroll;
    private (string Text, bool Error, long Until)? _msg;
    private bool _quit;

    private readonly string _me, _host;
    private readonly bool _admin;
    private Sampler? _sampler;

    public App(Options o)
    {
        _sort = o.Sort;
        _desc = o.SortDesc ?? DefaultDesc(o.Sort);
        _tree = o.Tree;
        _filter = o.Filter;
        _pids = o.Pids;
        using var id = WindowsIdentity.GetCurrent();
        _me = id.Name;
        _admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        _host = Environment.MachineName;
        if (o.User != null) _onlyUser = o.User.Length == 0 ? _me : o.User;
    }

    // ───────────── main loop ─────────────
    public void Run(Terminal term, Sampler sampler)
    {
        _sampler = sampler;
        var waits = new WaitHandle[] { term.InputHandle, sampler.Updated };
        bool full = true;
        while (!_quit)
        {
            var (w, h) = term.Size;
            if (w != _scr.W || h != _scr.H) { _scr.Resize(w, h); full = true; }
            Draw();
            term.Write(_scr.Flush(full));
            full = false;

            WaitHandle.WaitAny(waits, 500);
            if (!_paused && sampler.Latest is { } f && f != _frame) _frame = f;
            if (sampler.Error is { } err && _msg == null) Message("Помилка збирання даних: " + err, true);
            foreach (var ev in term.ReadAvailable())
            {
                if (ev.Kind == InputKind.Resize) { full = true; continue; }
                if (ev is { Kind: InputKind.Key, Ctrl: true, Key: ConsoleKey.L }) { full = true; continue; }
                Handle(ev);
                if (_quit) break;
            }
            if (_msg is { } m && Environment.TickCount64 > m.Until) _msg = null;
        }
    }

    /// <summary>Non-interactive: renders a single frame (for --dump), optionally after replaying input events.</summary>
    public string RenderToText(Frame f, int w, int h, bool plain, IEnumerable<InputEvent>? input = null)
    {
        _frame = f;
        _scr.Resize(w, h);
        Draw();
        foreach (var e in input ?? [])
        {
            Handle(e);
            if (_quit) break;
            Draw();
        }
        return plain ? _scr.ToPlainText() : _scr.ToAnsiText();
    }

    /// <summary>
    /// Parses --keys for --dump: comma-separated F1…F12, Up, Down, Left, Right, PgUp, PgDn, Home, End, Enter, Esc,
    /// Space, Del, Bksp, "text:abc", "click:X:Y", "dclick:X:Y", "rclick:X:Y", "wheelup", "wheeldown" or single characters.
    /// </summary>
    public static List<InputEvent> ParseKeys(string spec)
    {
        var list = new List<InputEvent>();
        foreach (var raw in spec.Split(','))
        {
            string t = raw.Trim();
            if (t.Length == 0) continue;
            if (t.StartsWith("text:", StringComparison.OrdinalIgnoreCase))
            {
                foreach (char c in t[5..]) list.Add(CharEvent(c));
                continue;
            }
            var parts = t.Split(':');
            if (parts.Length == 3 && int.TryParse(parts[1], out int mx) && int.TryParse(parts[2], out int my))
            {
                var act = parts[0].ToLowerInvariant() switch
                {
                    "click" => MouseAction.LeftDown, "dclick" => MouseAction.DoubleClick, "rclick" => MouseAction.RightDown,
                    _ => throw new ArgumentException($"невідома дія миші «{parts[0]}»")
                };
                list.Add(new InputEvent(InputKind.Mouse, X: mx, Y: my, Mouse: act));
                continue;
            }
            ConsoleKey? key = t.ToLowerInvariant() switch
            {
                "up" => ConsoleKey.UpArrow, "down" => ConsoleKey.DownArrow, "left" => ConsoleKey.LeftArrow, "right" => ConsoleKey.RightArrow,
                "pgup" => ConsoleKey.PageUp, "pgdn" => ConsoleKey.PageDown, "home" => ConsoleKey.Home, "end" => ConsoleKey.End,
                "enter" => ConsoleKey.Enter, "esc" => ConsoleKey.Escape, "space" => ConsoleKey.Spacebar, "del" => ConsoleKey.Delete,
                "bksp" => ConsoleKey.Backspace, _ => null
            };
            if (key is { } k) { list.Add(new InputEvent(InputKind.Key, k, k == ConsoleKey.Spacebar ? ' ' : '\0')); continue; }
            if (t.ToLowerInvariant() is "wheelup" or "wheeldown")
            {
                list.Add(new InputEvent(InputKind.Mouse, Mouse: t.ToLowerInvariant() == "wheelup" ? MouseAction.WheelUp : MouseAction.WheelDown));
                continue;
            }
            if (t.Length is 2 or 3 && (t[0] is 'F' or 'f') && int.TryParse(t[1..], out int fn) && fn is >= 1 and <= 12)
            {
                list.Add(new InputEvent(InputKind.Key, ConsoleKey.F1 + (fn - 1)));
                continue;
            }
            if (t.Length == 1) { list.Add(CharEvent(t[0])); continue; }
            throw new ArgumentException($"невідома клавіша «{t}»");
        }
        return list;
    }

    private static InputEvent CharEvent(char c)
    {
        var key = char.IsAsciiLetter(c) ? (ConsoleKey)char.ToUpperInvariant(c) : (ConsoleKey)0;
        return new InputEvent(InputKind.Key, key, c, Shift: char.IsUpper(c));
    }

    private void Message(string text, bool error = false) =>
        _msg = (text, error, Environment.TickCount64 + (error ? 6000 : 3000));

    // ───────────── rows ─────────────
    private void BuildRows(Frame f)
    {
        IEnumerable<ProcSample> items = f.Procs.Items;
        if (_onlyUser != null) items = items.Where(p => UserMatches(p.Static.User, _onlyUser));
        if (_pids != null) items = items.Where(p => _pids.Contains(p.Pid));
        if (_filter.Length > 0) items = items.Where(p => FilterMatch(p, _filter));
        var list = items.ToList();
        var sort = _sort;
        int sign = _desc ? -1 : 1;
        Comparison<ProcSample> cmp = (a, b) =>
        {
            int c = Columns.Compare(sort, a, b) * sign;
            return c != 0 ? c : a.Pid.CompareTo(b.Pid);
        };

        var rows = new List<Row>(list.Count);
        if (!_tree)
        {
            list.Sort(cmp);
            foreach (var p in list) rows.Add(new Row { P = p });
        }
        else
        {
            var byPid = new Dictionary<int, ProcSample>(list.Count);
            foreach (var p in list) byPid[p.Pid] = p;
            var kids = new Dictionary<ProcKey, List<ProcSample>>();
            var roots = new List<ProcSample>();
            foreach (var p in list)
            {
                // A parent PID can be reused by a newer process: the parent must have started first.
                // System (4) has no usable start time, so kernel processes (Registry, Secure System) attach to it anyway.
                if (p.ParentPid != p.Pid && byPid.TryGetValue(p.ParentPid, out var par) && par.Key != p.Key
                    && (par.StartTime <= p.StartTime || par.Pid == 4))
                {
                    if (!kids.TryGetValue(par.Key, out var l)) kids[par.Key] = l = [];
                    l.Add(p);
                }
                else roots.Add(p);
            }
            roots.Sort(cmp);
            foreach (var l in kids.Values) l.Sort(cmp);
            var seen = new HashSet<ProcKey>();

            void Walk(ProcSample p, string indent, bool last, int depth, ProcKey? parent)
            {
                if (!seen.Add(p.Key)) return;
                bool has = kids.TryGetValue(p.Key, out var ch);
                bool col = has && _collapsed.Contains(p.Key);
                string prefix = depth == 0 ? (col ? "+ " : "") : indent + (last ? "└" : "├") + (col ? "+ " : "─ ");
                rows.Add(new Row { P = p, Prefix = prefix, HasChildren = has, Collapsed = col, Depth = depth, Parent = parent });
                if (!has || col) return;
                string childIndent = depth == 0 ? "" : indent + (last ? "  " : "│ ");
                for (int i = 0; i < ch!.Count; i++) Walk(ch[i], childIndent, i == ch.Count - 1, depth + 1, p.Key);
            }

            foreach (var r in roots) Walk(r, "", true, 0, null);
            foreach (var p in list) if (!seen.Contains(p.Key)) Walk(p, "", true, 0, null);
        }
        _rows = rows;

        int idx = -1;
        if (_sel is { } k) idx = rows.FindIndex(r => r.P.Key == k);
        if (idx < 0) idx = Math.Clamp(_selIndex, 0, Math.Max(0, rows.Count - 1));
        _selIndex = idx;
        _sel = rows.Count > 0 ? rows[idx].P.Key : null;
    }

    private static bool UserMatches(string? full, string want)
    {
        if (full == null) return false;
        if (want.Contains('\\')) return full.Equals(want, StringComparison.OrdinalIgnoreCase);
        return full.Equals(want, StringComparison.OrdinalIgnoreCase) || full.EndsWith("\\" + want, StringComparison.OrdinalIgnoreCase);
    }

    private static bool FilterMatch(ProcSample p, string q) =>
        p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
        || p.Pid.ToString() == q
        || (p.Static.CommandLine?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
        || (p.Static.User?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
        || (p.Static.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
        || (p.Window?.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool SearchMatch(ProcSample p, string q) =>
        p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
        || (p.Static.CommandLine?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);

    private Row? Selected => _selIndex >= 0 && _selIndex < _rows.Count ? _rows[_selIndex] : null;

    private void Select(int idx)
    {
        if (_rows.Count == 0) return;
        _selIndex = Math.Clamp(idx, 0, _rows.Count - 1);
        _sel = _rows[_selIndex].P.Key;
    }

    private void Move(int delta) => Select(_selIndex + delta);

    private void EnsureVisible()
    {
        if (_selIndex < _top) _top = _selIndex;
        if (_selIndex >= _top + _page) _top = _selIndex - _page + 1;
        _top = Math.Clamp(_top, 0, Math.Max(0, _rows.Count - _page));
    }

    private bool FindMatch(int start, int dir)
    {
        if (_search.Length == 0 || _rows.Count == 0) return false;
        int n = _rows.Count;
        for (int i = 0; i < n; i++)
        {
            int idx = ((start + dir * i) % n + n) % n;
            if (SearchMatch(_rows[idx].P, _search)) { Select(idx); return true; }
        }
        return false;
    }

    private void SetSort(ColId col, bool toggle = true)
    {
        if (col == _sort) { if (toggle) _desc = !_desc; }
        else { _sort = col; _desc = DefaultDesc(col); }
    }

    // ───────────── input ─────────────
    /// <summary>Command key that does not depend on the keyboard layout (Ukrainian «й» is still q).</summary>
    private static char Cmd(InputEvent e)
    {
        if (e.Char is >= ' ' and < (char)0x7F) return e.Char;
        int vk = (int)e.Key;
        if (vk is >= 'A' and <= 'Z') return e.Shift ? (char)vk : char.ToLowerInvariant((char)vk);
        if (vk is >= '0' and <= '9' && !e.Shift) return (char)vk;
        return vk switch
        {
            0xDB => e.Shift ? '{' : '[',
            0xDD => e.Shift ? '}' : ']',
            0xDC => e.Shift ? '|' : '\\',
            0xBF => e.Shift ? '?' : '/',
            0xBB => e.Shift ? '+' : '=',
            0xBD => e.Shift ? '_' : '-',
            0xBC => e.Shift ? '<' : ',',
            0xBE => e.Shift ? '>' : '.',
            0x6B => '+', 0x6D => '-', 0x6A => '*',
            _ => '\0'
        };
    }

    private void Handle(InputEvent e)
    {
        if (e.Kind == InputKind.Mouse) { HandleMouse(e); return; }
        if (e.Ctrl && e.Key is ConsoleKey.C or ConsoleKey.Q) { _quit = true; return; }
        switch (_mode)
        {
            case Mode.Search: HandleSearch(e); return;
            case Mode.Filter: HandleFilter(e); return;
            case Mode.Confirm:
            {
                char c = e.Key == ConsoleKey.Enter ? 'n' : Cmd(e);
                var act = _confirm;
                _mode = Mode.Normal;
                _confirm = null;
                if (e.Key != ConsoleKey.Escape) act?.Invoke(c);
                return;
            }
            case Mode.Help:
                if (ScrollPopup(e)) return;
                _mode = Mode.Normal;
                return;
            case Mode.Details:
                if (ScrollPopup(e)) return;
                if (e.Key is ConsoleKey.Escape or ConsoleKey.Enter or ConsoleKey.F10 || Cmd(e) is 'q' or 'e')
                    _mode = Mode.Normal;
                else if (e.Key is ConsoleKey.F9 || Cmd(e) == 'k') { _mode = Mode.Normal; AskKill(); }
                return;
            case Mode.Menu: HandleMenu(e); return;
        }
        HandleNormal(e);
    }

    private bool ScrollPopup(InputEvent e)
    {
        switch (e.Key)
        {
            case ConsoleKey.UpArrow: _popupScroll = Math.Max(0, _popupScroll - 1); return true;
            case ConsoleKey.DownArrow: _popupScroll++; return true;
            case ConsoleKey.PageUp: _popupScroll = Math.Max(0, _popupScroll - 10); return true;
            case ConsoleKey.PageDown: _popupScroll += 10; return true;
            case ConsoleKey.Home: _popupScroll = 0; return true;
        }
        return false;
    }

    private void HandleNormal(InputEvent e)
    {
        switch (e.Key)
        {
            case ConsoleKey.UpArrow: Move(-1); return;
            case ConsoleKey.DownArrow: Move(1); return;
            case ConsoleKey.PageUp: Move(-_page); return;
            case ConsoleKey.PageDown: Move(_page); return;
            case ConsoleKey.Home: Select(0); return;
            case ConsoleKey.End: Select(_rows.Count - 1); return;
            case ConsoleKey.LeftArrow: CollapseOrParent(); return;
            case ConsoleKey.RightArrow: Expand(); return;
            case ConsoleKey.Enter: OpenDetails(); return;
            case ConsoleKey.Spacebar: ToggleTag(); return;
            case ConsoleKey.Delete: AskKill(); return;
            case ConsoleKey.Escape:
                if (_filter.Length > 0) { _filter = ""; Message("Фільтр скинуто"); }
                return;
            case ConsoleKey.F1: OpenHelp(); return;
            case ConsoleKey.F3: StartSearch(); return;
            case ConsoleKey.F4: StartFilter(); return;
            case ConsoleKey.F5: ToggleTree(); return;
            case ConsoleKey.F6: OpenSortMenu(); return;
            case ConsoleKey.F7: ChangePriority(+1); return;
            case ConsoleKey.F8: ChangePriority(-1); return;
            case ConsoleKey.F9: AskKill(); return;
            case ConsoleKey.F10: _quit = true; return;
        }
        switch (Cmd(e))
        {
            case 'q': _quit = true; break;
            case 'h' or '?': OpenHelp(); break;
            case '/': StartSearch(); break;
            case '\\': StartFilter(); break;
            case 't': ToggleTree(); break;
            case '<': ShiftSort(-1); break;
            case '>' or '.': ShiftSort(+1); break;
            case 'P': SetSort(ColId.Cpu, false); break;
            case 'M': SetSort(ColId.Ws, false); break;
            case 'T': SetSort(ColId.Time, false); break;
            case 'N': SetSort(ColId.Pid, false); break;
            case 'I': _desc = !_desc; break;
            case ']': ChangePriority(+1); break;
            case '[': ChangePriority(-1); break;
            case 'k': AskKill(); break;
            case 's': ToggleSuspend(); break;
            case 'e': OpenDetails(); break;
            case 'c': TagWithChildren(); break;
            case 'U': _tagged.Clear(); Message("Позначки знято"); break;
            case 'u':
                _onlyUser = _onlyUser == null ? _me : null;
                Message(_onlyUser == null ? "Показано процеси всіх користувачів" : $"Лише процеси {ShortUser(_onlyUser)}");
                break;
            case 'p':
                _cmd = (CmdMode)(((int)_cmd + 1) % 3);
                Message(_cmd switch { CmdMode.Full => "Команда: повний шлях і аргументи", CmdMode.Name => "Команда: лише ім'я", _ => "Команда: ім'я та аргументи" });
                break;
            case 'g': _showGraphs = !_showGraphs; break;
            case '1': _showCores = !_showCores; break;
            case 'z' or 'Z':
                _paused = !_paused;
                if (_sampler != null) _sampler.Paused = _paused;
                break;
            case 'w': SwitchToWindow(); break;
            case 'o':
                if (Selected?.P.Static.Path is { } path) ProcessActions.OpenFileLocation(path);
                else Message("Шлях до файлу невідомий", true);
                break;
            case '+' or '=': Expand(); break;
            case '-': Collapse(); break;
            case '*': _collapsed.Clear(); break;
        }
    }

    private void HandleSearch(InputEvent e)
    {
        switch (e.Key)
        {
            case ConsoleKey.Escape or ConsoleKey.Enter: _mode = Mode.Normal; return;
            case ConsoleKey.F3 when e.Shift: FindMatch(_selIndex - 1, -1); return;
            case ConsoleKey.F3 or ConsoleKey.DownArrow: FindMatch(_selIndex + 1, 1); return;
            case ConsoleKey.UpArrow: FindMatch(_selIndex - 1, -1); return;
            case ConsoleKey.Backspace:
                if (_search.Length > 0) _search = _search[..^1];
                FindMatch(_selIndex, 1);
                return;
        }
        if (e.Ctrl && e.Key == ConsoleKey.U) { _search = ""; return; }
        if (e.Char >= ' ' && !e.Ctrl && !e.Alt)
        {
            _search += e.Char;
            FindMatch(_selIndex, 1);
        }
    }

    private void HandleFilter(InputEvent e)
    {
        switch (e.Key)
        {
            case ConsoleKey.Escape: _filter = ""; _mode = Mode.Normal; return;
            case ConsoleKey.Enter: _mode = Mode.Normal; return;
            case ConsoleKey.UpArrow: Move(-1); return;
            case ConsoleKey.DownArrow: Move(1); return;
            case ConsoleKey.PageUp: Move(-_page); return;
            case ConsoleKey.PageDown: Move(_page); return;
            case ConsoleKey.Backspace:
                if (_filter.Length > 0) _filter = _filter[..^1];
                return;
        }
        if (e.Ctrl && e.Key == ConsoleKey.U) { _filter = ""; return; }
        if (e.Char >= ' ' && !e.Ctrl && !e.Alt) _filter += e.Char;
    }

    private void HandleMenu(InputEvent e)
    {
        var m = _menu!;
        switch (e.Key)
        {
            case ConsoleKey.UpArrow: m.Index = NextItem(m, m.Index, -1); return;
            case ConsoleKey.DownArrow: m.Index = NextItem(m, m.Index, 1); return;
            case ConsoleKey.Home: m.Index = NextItem(m, -1, 1); return;
            case ConsoleKey.End: m.Index = NextItem(m, m.Items.Count, -1); return;
            case ConsoleKey.Enter or ConsoleKey.RightArrow: RunMenuItem(m.Index); return;
            case ConsoleKey.Escape or ConsoleKey.LeftArrow or ConsoleKey.F10: _mode = Mode.Normal; return;
        }
        if (Cmd(e) == 'q') _mode = Mode.Normal;
    }

    private static int NextItem(Menu m, int from, int dir)
    {
        for (int i = from + dir; i >= 0 && i < m.Items.Count; i += dir)
            if (m.Items[i].Run != null) return i;
        return Math.Clamp(from, 0, m.Items.Count - 1);
    }

    private void RunMenuItem(int i)
    {
        if (_menu == null || i < 0 || i >= _menu.Items.Count || _menu.Items[i].Run is not { } run) return;
        _mode = Mode.Normal;
        run();
    }

    // ───────────── mouse ─────────────
    private void HandleMouse(InputEvent e)
    {
        var (px, py, pw, ph) = _popup;
        bool inPopup = e.X >= px && e.X < px + pw && e.Y >= py && e.Y < py + ph;
        switch (_mode)
        {
            case Mode.Menu:
                if (e.Mouse == MouseAction.WheelUp) { _menu!.Index = NextItem(_menu, _menu.Index, -1); return; }
                if (e.Mouse == MouseAction.WheelDown) { _menu!.Index = NextItem(_menu, _menu.Index, 1); return; }
                if (!inPopup) { _mode = Mode.Normal; return; }
                int item = e.Y - py - 1 + _menuScroll;
                if (e.Mouse is MouseAction.LeftDown or MouseAction.DoubleClick && item >= 0 && item < _menu!.Items.Count)
                {
                    _menu.Index = item;
                    RunMenuItem(item);
                }
                return;
            case Mode.Help or Mode.Details:
                if (e.Mouse == MouseAction.WheelUp) _popupScroll = Math.Max(0, _popupScroll - 3);
                else if (e.Mouse == MouseAction.WheelDown) _popupScroll += 3;
                else if (!inPopup) _mode = Mode.Normal;
                return;
            case Mode.Confirm:
                _mode = Mode.Normal;
                return;
            case Mode.Search or Mode.Filter:
                if (e.Mouse is MouseAction.LeftDown or MouseAction.RightDown or MouseAction.DoubleClick) _mode = Mode.Normal;
                break;
        }

        if (e.Mouse == MouseAction.WheelUp) { Move(-3); return; }
        if (e.Mouse == MouseAction.WheelDown) { Move(3); return; }
        if (e.Mouse == MouseAction.None) return;

        if (e.Y == _tableHeaderY)
        {
            foreach (var (x0, x1, id) in _headerHits)
                if (e.X >= x0 && e.X < x1) { SetSort(id); return; }
            return;
        }
        if (e.Y == _scr.H - 1)
        {
            foreach (var (x0, x1, act) in _footerHits)
                if (e.X >= x0 && e.X < x1) { act(); return; }
            return;
        }
        if (e.Y >= _rowsY && e.Y < _rowsY + _page)
        {
            int idx = _top + (e.Y - _rowsY);
            if (idx >= _rows.Count) return;
            Select(idx);
            if (e.Mouse == MouseAction.DoubleClick) OpenDetails();
            else if (e.Mouse == MouseAction.RightDown) OpenActionMenu(e.X, e.Y);
        }
    }

    // ───────────── views & actions ─────────────
    private void OpenHelp() { _mode = Mode.Help; _popupScroll = 0; }

    private void StartSearch()
    {
        if (_mode == Mode.Search) { FindMatch(_selIndex + 1, 1); return; }
        _mode = Mode.Search;
        _search = "";
    }

    private void StartFilter() => _mode = Mode.Filter;

    private void ToggleTree()
    {
        _tree = !_tree;
        Message(_tree ? "Дерево процесів" : "Плоский список");
    }

    private void ShiftSort(int dir)
    {
        var cols = Columns.All;
        int i = Array.FindIndex(cols, c => c.Id == _sort);
        int n = cols.Length;
        var next = cols[((i + dir) % n + n) % n].Id;
        SetSort(next, false);
        Message("Сортування: " + Get(next).SortName);
    }

    private void OpenSortMenu()
    {
        var items = new List<(string, Action?)>();
        int cur = 0;
        foreach (var c in Columns.All)
        {
            var id = c.Id;
            if (id == _sort) cur = items.Count;
            string mark = id == _sort ? (_desc ? "▼ " : "▲ ") : "  ";
            items.Add((mark + c.SortName, () => SetSort(id)));
        }
        OpenMenu(new Menu { Title = "Сортувати за", Items = items, Index = cur });
    }

    private void OpenMenu(Menu m)
    {
        _menu = m;
        _menuScroll = 0;
        if (m.Items[m.Index].Run == null) m.Index = NextItem(m, m.Index, 1);
        _mode = Mode.Menu;
    }

    private void OpenActionMenu(int x, int y)
    {
        if (Selected is not { } row) return;
        var p = row.P;
        int n = TargetCount();
        string who = n > 1 ? $"{n} позначених" : $"{p.Name} ({p.Pid})";
        var items = new List<(string, Action?)>
        {
            ("Деталі                Enter", OpenDetails),
            (_tagged.Contains(p.Key) ? "Зняти позначку        Пробіл" : "Позначити             Пробіл", () => ToggleTag(false)),
            ("Позначити з дочірніми     c", TagWithChildren),
            ("", null),
            ("Завершити                F9", AskKill),
            ("Завершити разом із дочірніми", () => AskKill(tree: true)),
            (p.Suspended ? "Відновити                 s" : "Призупинити               s", ToggleSuspend),
            ("Пріоритет…", OpenPriorityMenu),
            ("", null),
            ("Перейти до вікна          w", p.Window != null ? SwitchToWindow : null),
            ("Відкрити розташування     o", p.Static.Path != null ? () => ProcessActions.OpenFileLocation(p.Static.Path) : null),
            ("Фільтр за цим іменем", () => { _filter = p.Name; Message("Фільтр: " + p.Name); }),
        };
        OpenMenu(new Menu { Title = who, Items = items, AnchorX = x, AnchorY = y });
    }

    private static readonly (int Base, uint Class, string Name)[] Prio =
    [
        (4, 0x40, "Низький"), (6, 0x4000, "Нижче звичайного"), (8, 0x20, "Звичайний"),
        (10, 0x8000, "Вище звичайного"), (13, 0x80, "Високий"), (24, 0x100, "Реального часу"),
    ];

    private static int PrioIndex(int basePri)
    {
        int best = 2, dist = int.MaxValue;
        for (int i = 0; i < Prio.Length; i++)
        {
            int d = Math.Abs(Prio[i].Base - basePri);
            if (d < dist) { dist = d; best = i; }
        }
        return best;
    }

    private void OpenPriorityMenu()
    {
        if (Selected is not { } row) return;
        int cur = PrioIndex(row.P.BasePriority);
        var items = new List<(string, Action?)>();
        for (int i = Prio.Length - 1; i >= 0; i--)
        {
            int k = i;
            string label = (i == cur ? "• " : "  ") + Prio[i].Name + (i == 5 ? " (обережно)" : "");
            items.Add((label, () => SetPriority(k)));
        }
        OpenMenu(new Menu { Title = "Пріоритет", Items = items, Index = Prio.Length - 1 - cur });
    }

    private int TargetCount() => _tagged.Count > 0 ? Targets().Count : (Selected != null ? 1 : 0);

    /// <summary>Tagged processes, or the selected one when nothing is tagged.</summary>
    private List<ProcSample> Targets()
    {
        if (_frame == null) return [];
        if (_tagged.Count > 0) return _frame.Procs.Items.Where(p => _tagged.Contains(p.Key)).ToList();
        return Selected is { } r ? [r.P] : [];
    }

    private void ToggleTag() => ToggleTag(true);

    private void ToggleTag(bool advance)
    {
        if (Selected is not { } r) return;
        if (!_tagged.Remove(r.P.Key)) _tagged.Add(r.P.Key);
        if (advance) Move(1);
    }

    private void TagWithChildren()
    {
        if (Selected is not { } r) return;
        _tagged.Add(r.P.Key);
        foreach (var d in Descendants(r.P)) _tagged.Add(d.Key);
    }

    private List<ProcSample> Descendants(ProcSample root)
    {
        var result = new List<ProcSample>();
        if (_frame == null) return result;
        var byParent = _frame.Procs.Items.ToLookup(p => p.ParentPid);
        var queue = new Queue<ProcSample>();
        var seen = new HashSet<ProcKey> { root.Key };
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var c in byParent[cur.Pid])
            {
                if (c.StartTime < cur.StartTime || !seen.Add(c.Key)) continue;
                result.Add(c);
                queue.Enqueue(c);
            }
        }
        return result;
    }

    private void AskKill() => AskKill(false);

    private void AskKill(bool tree)
    {
        var t = Targets();
        if (t.Count == 0) return;
        bool critical = t.Any(p => p.Pid <= 4 || ProcessActions.IsCritical(p.Name));
        string what = t.Count == 1 ? $"«{t[0].Name}» (PID {t[0].Pid})" : $"{t.Count} позначених процесів";
        _confirmText = (critical ? "⚠ Системний процес: Windows може аварійно завершитися! " : "") +
                       $"Завершити {what}{(tree ? " разом із дочірніми" : "")}?";
        _confirmHint = tree ? "y — так   n — ні" : "y — так   t — разом із дочірніми   n — ні";
        _confirm = c =>
        {
            if (c == 'y') KillAll(t, tree);
            else if (c == 't') KillAll(t, true);
        };
        _mode = Mode.Confirm;
    }

    private void KillAll(List<ProcSample> targets, bool tree)
    {
        var order = new List<ProcSample>();
        var seen = new HashSet<ProcKey>();
        foreach (var p in targets)
        {
            if (tree)
            {
                var d = Descendants(p);
                d.Reverse(); // deepest first
                foreach (var c in d) if (seen.Add(c.Key)) order.Add(c);
            }
            if (seen.Add(p.Key)) order.Add(p);
        }
        int ok = 0;
        string? err = null;
        foreach (var p in order)
        {
            var e = ProcessActions.Kill(p.Pid);
            if (e == null) ok++;
            else err ??= $"{p.Name} ({p.Pid}): {e}";
        }
        _tagged.Clear();
        Message(err == null ? $"Завершено процесів: {ok}" : $"Завершено {ok}; помилка — {err}", err != null);
        _sampler?.RefreshNow();
    }

    private void ToggleSuspend()
    {
        var t = Targets();
        if (t.Count == 0) return;
        bool resume = t.All(p => p.Suspended);
        void Do()
        {
            int ok = 0;
            string? err = null;
            foreach (var p in t)
            {
                var e = resume ? ProcessActions.Resume(p.Pid) : ProcessActions.Suspend(p.Pid);
                if (e == null) ok++;
                else err ??= $"{p.Name} ({p.Pid}): {e}";
            }
            Message(err == null ? $"{(resume ? "Відновлено" : "Призупинено")}: {ok}" : $"Помилка — {err}", err != null);
            _sampler?.RefreshNow();
        }
        if (!resume && t.Any(p => p.Pid <= 4 || ProcessActions.IsCritical(p.Name)))
        {
            _confirmText = "⚠ Призупинення системного процесу може «заморозити» Windows. Продовжити?";
            _confirmHint = "y — так   n — ні";
            _confirm = c => { if (c == 'y') Do(); };
            _mode = Mode.Confirm;
        }
        else Do();
    }

    private void ChangePriority(int delta)
    {
        var t = Targets();
        if (t.Count == 0) return;
        int ok = 0;
        string? err = null, last = null;
        foreach (var p in t)
        {
            int i = PrioIndex(p.BasePriority);
            int ni = Math.Clamp(i + delta, 0, 4); // the keyboard never goes to real-time
            if (ni == i) continue;
            var e = ProcessActions.SetPriority(p.Pid, Prio[ni].Class);
            if (e == null) { ok++; last = $"{p.Name} → {Prio[ni].Name}"; }
            else err ??= $"{p.Name}: {e}";
        }
        if (err != null) Message("Пріоритет: " + err, true);
        else if (ok == 1) Message("Пріоритет " + last);
        else if (ok > 1) Message($"Пріоритет змінено для {ok} процесів");
        else Message(delta > 0 ? "Пріоритет уже найвищий (реального часу — через меню)" : "Пріоритет уже найнижчий");
        _sampler?.RefreshNow();
    }

    private void SetPriority(int index)
    {
        var t = Targets();
        string? err = null;
        foreach (var p in t)
            err ??= ProcessActions.SetPriority(p.Pid, Prio[index].Class) is { } e ? $"{p.Name}: {e}" : null;
        Message(err ?? $"Пріоритет: {Prio[index].Name}", err != null);
        _sampler?.RefreshNow();
    }

    private void SwitchToWindow()
    {
        if (Selected?.P.Window is { } w) ProcessActions.SwitchTo(w.Hwnd);
        else Message("У процесу немає видимого вікна", true);
    }

    private void OpenDetails()
    {
        if (Selected is not { } r) return;
        _detailsKey = r.P.Key;
        _detailsLast = r.P;
        _popupScroll = 0;
        _mode = Mode.Details;
    }

    private void Collapse()
    {
        if (!_tree || Selected is not { } r || !r.HasChildren) return;
        _collapsed.Add(r.P.Key);
    }

    private void Expand()
    {
        if (!_tree || Selected is not { } r) return;
        _collapsed.Remove(r.P.Key);
    }

    private void CollapseOrParent()
    {
        if (!_tree || Selected is not { } r) return;
        if (r.HasChildren && !r.Collapsed) { _collapsed.Add(r.P.Key); return; }
        if (r.Parent is { } pk)
        {
            int idx = _rows.FindIndex(x => x.P.Key == pk);
            if (idx >= 0) Select(idx);
        }
    }
}
