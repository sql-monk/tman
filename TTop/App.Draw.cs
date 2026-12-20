using TMan.Core;
using static TTop.Columns;

namespace TTop;

public sealed partial class App
{
    // ───────────── palette (truecolor; -1 = terminal default, so the UI follows the user's theme) ─────────────
    private const int Cyan = 0x5FAFD7, Green = 0x5FD75F, Red = 0xFF5F5F, Yellow = 0xFFD75F, Orange = 0xFFAF5F,
        Magenta = 0xD787D7, Purple = 0xAF87FF, Blue = 0x5F87D7, Dim = 0x7A7A7A, Gray = 0xA8A8A8;
    private const int HdrBg = 0x4E9A6A, HdrSortBg = 0x5FAFD7, HdrFg = 0x0A0A0A;
    private const int SelBg = 0x2F5F8F, SelFg = 0xFFFFFF;
    private const int PopBg = 0x1C2129, PopFg = 0xDADADA, PopBorder = 0x5FAFD7;

    private static readonly Style Def = Style.Default;
    private static readonly Style Lbl = new(Cyan);
    private static readonly Style Val = new(-1, -1, true);
    private static readonly Style DimS = new(Dim);
    private static readonly Style Bracket = new(-1, -1, true);

    private int _tableHeaderY = -1, _rowsY, _menuScroll;
    private readonly List<(int X0, int X1, ColId Id)> _headerHits = [];
    private readonly List<(int X0, int X1, Action Act)> _footerHits = [];
    private (int X, int Y, int W, int H) _popup;

    private void Draw()
    {
        _scr.Clear();
        _popup = (0, 0, 0, 0);
        int W = _scr.W, H = _scr.H;
        if (_frame is not { } f)
        {
            string t = "ttop: збираю дані…";
            _scr.Put(Math.Max(0, (W - t.Length) / 2), H / 2, t, Lbl);
            return;
        }
        BuildRows(f);

        // Layout: per-core bars, meters + info, history graphs, table, footer. Shrink the top part on small screens.
        int coreCols = 0, coreRows = 0;
        int cores = f.Sys.CoreUtil.Length;
        if (_showCores && cores > 0) (coreCols, coreRows) = CoreLayout(cores, W, H);
        int meterRows = MeterRows(f, W);
        int graphRows = !_showGraphs ? 0 : Math.Min(3 + (HasTemp ? 1 : 0), H >= 52 ? 4 : H >= 44 ? 3 : H >= 34 ? 2 : H >= 26 ? 1 : 0);
        int budget = Math.Max(0, H - 7); // keep ≥ 5 table rows
        if (coreRows + meterRows + graphRows > budget) graphRows = Math.Max(0, budget - coreRows - meterRows);
        if (coreRows + meterRows + graphRows > budget) coreRows = 0;
        if (meterRows > budget) meterRows = 0;

        int y = 0;
        if (coreRows > 0) { DrawCores(f, y, coreCols, coreRows); y += coreRows; }
        if (meterRows > 0) { DrawMeters(f, y, meterRows); y += meterRows; }
        if (graphRows > 0) { DrawGraphs(f, y, graphRows); y += graphRows; }
        DrawTable(f, y, H - 1);
        DrawFooter(H - 1);

        switch (_mode)
        {
            case Mode.Help: DrawHelp(); break;
            case Mode.Details: DrawDetails(f); break;
            case Mode.Menu: DrawMenu(); break;
        }
    }

    // ───────────── meters ─────────────
    private static (int Cols, int Rows) CoreLayout(int n, int W, int H)
    {
        int maxCols = Math.Clamp(W / 22, 1, 8);
        int minCols = Math.Min(W >= 80 ? 2 : 1, maxCols);
        int target = H >= 45 ? 8 : H >= 32 ? 6 : 4;
        int cols = maxCols;
        for (int c = minCols; c <= maxCols; c++)
            if ((n + c - 1) / c <= target) { cols = c; break; }
        return (cols, (n + cols - 1) / cols);
    }

    private void DrawCores(Frame f, int y, int cols, int rows)
    {
        var cu = f.Sys.CoreUtil;
        var ck = f.Sys.CoreKernel;
        int n = cu.Length, W = _scr.W, colW = W / cols;
        var temps = f.Sys.CoreTemp;
        bool hasTemps = temps.Length == n;
        int lw = Math.Max(3, (n - 1).ToString().Length + 1);
        for (int i = 0; i < n; i++)
        {
            int c = i / rows, r = i % rows;
            if (r >= rows) continue;
            int x = c * colW;
            int w = c == cols - 1 ? W - x : colW - 1;
            double kern = ck.Length > i ? ck[i] : 0, user = Math.Max(0, cu[i] - kern);
            // the temperature column: the core's own temperature (both threads of a P-core show the same value)
            var tail = hasTemps ? (double.IsNaN(temps[i]) ? "—" : temps[i].ToString("0", Inv) + "°", TempColor(temps[i]), 4) : ("", -1, 0);
            DrawMeter(x, y + r, w, i.ToString().PadLeft(lw), [(user / 100, Green), (kern / 100, Red)], Pct(cu[i]) + "%", 5, tail);
        }
    }

    private const string Eighths = " ▏▎▍▌▋▊▉█"; // index = eighths of the cell filled from the left
    private const int Track = 0x2E333B;          // the empty part of a bar

    /// <summary>
    /// Solid bar: <c>label ██████████▍     text</c>. Segments are fractions of the bar with their colour. Partial-block
    /// glyphs give 1/8-cell precision; a cell shared by two segments shows the first as glyph and the next as background.
    /// </summary>
    private void DrawMeter(int x, int y, int w, string label, (double Frac, int Color)[] segs, string text, int textW,
        (string Text, int Color, int Width) tail = default)
    {
        int lw = Screen.TextWidth(label);
        textW = Math.Max(textW, Screen.TextWidth(text));
        int tailW = tail.Width > 0 ? Math.Max(tail.Width, Screen.TextWidth(tail.Text)) + 1 : 0;
        int inner = w - lw - 2 - textW - tailW;
        if (inner < 4 && tailW > 0) { inner += tailW; tailW = 0; } // too narrow: drop the extra column first
        if (inner < 4) return;
        if (tailW > 0) _scr.PutPadded(x + w - tailW + 1, y, tail.Text, new Style(tail.Color), tailW - 1, right: true);
        _scr.Put(x, y, label, Lbl);
        int bx = x + lw + 1;
        int units = inner * 8;
        var ends = new int[segs.Length];
        double acc = 0;
        for (int k = 0; k < segs.Length; k++)
        {
            double fr = segs[k].Frac;
            if (!double.IsNaN(fr) && fr > 0) acc += fr;
            ends[k] = (int)Math.Round(Math.Clamp(acc, 0, 1) * units);
        }
        for (int i = 0; i < inner; i++)
        {
            int start = i * 8, k = 0;
            while (k < segs.Length && ends[k] <= start) k++;
            if (k == segs.Length) { _scr.Put(bx + i, y, " ", new Style(-1, Track)); continue; }
            int fill = ends[k] - start;
            if (fill >= 8) { _scr.Put(bx + i, y, "█", new Style(segs[k].Color, Track)); continue; }
            int j = k + 1;
            while (j < segs.Length && ends[j] <= ends[k]) j++;
            _scr.Put(bx + i, y, Eighths[fill].ToString(), new Style(segs[k].Color, j < segs.Length ? segs[j].Color : Track));
        }
        _scr.PutPadded(bx + inner + 1, y, text, new Style(Gray), textW, right: true);
    }

    /// <summary>Temperature colour: green up to ~45 °C, yellow around 65 °C, red from ~95 °C.</summary>
    private static int TempColor(double c) => double.IsNaN(c) ? Dim : Grad((c - 30) / 70 * 100);

    private static string Celsius(double c) => double.IsNaN(c) ? "—" : c.ToString("0", Inv) + "°C";

    /// <summary>The machine has a CPU temperature sensor that user mode can read (see TMan.Core.CpuThermal).</summary>
    private static bool HasTemp => SystemCollector.TempSource.Length > 0;

    /// <summary>Wide: meters left, 5 info lines right. Narrow: meters (one GPU at most), then one info line.</summary>
    private static int GpuMeters(Frame f, int W) => Math.Min(W >= 90 ? 2 : 1, f.Sys.Gpus.Count);

    private static int MeterRows(Frame f, int W)
    {
        int left = 3 + (HasTemp ? 1 : 0) + GpuMeters(f, W);
        return W >= 90 ? Math.Max(5, left) : left + 1;
    }

    private void DrawMeters(Frame f, int y, int rows)
    {
        var s = f.Sys;
        int W = _scr.W;
        bool two = W >= 90;
        int lw = two ? W / 2 - 1 : W;

        // left: CPU average, temperature, memory, commit, GPUs; one text width so all bars end in one column
        var meters = new List<(string Label, (double, int)[] Segs, string Text, double Temp)>
        {
            (" ЦП", [(s.CpuUser / 100, Green), (s.CpuKernel / 100, Red)], Pct(s.CpuTotal) + "%", double.NaN),
        };
        if (HasTemp)
            meters.Add(("Тем", [(s.CpuTemp / 100, TempColor(s.CpuTemp))], Celsius(s.CpuTemp), double.NaN));
        double total = s.MemTotal, avail = s.MemAvail, inUse = Math.Max(0, total - avail);
        double modified = double.IsNaN(s.Modified) ? 0 : Math.Min(s.Modified, inUse);
        double standby = double.IsNaN(s.Standby) ? 0 : Math.Min(s.Standby, avail);
        if (total > 0)
            meters.Add(("Пам", [((inUse - modified) / total, Green), (modified / total, Orange), (standby / total, Blue)],
                $"{Size(inUse)}/{Size(total)}", double.NaN));
        if (s.CommitLimit > 0)
            meters.Add(("Вид", [((double)s.CommitTotal / s.CommitLimit, Magenta)], $"{Size(s.CommitTotal)}/{Size(s.CommitLimit)}", double.NaN));
        int gi = 0;
        foreach (var g in s.Gpus.OrderByDescending(g => g.DedicatedTotal).Take(GpuMeters(f, W)))
        {
            string mem = g.DedicatedTotal > 0 ? $" {Size(g.DedicatedUsed)}/{Size(g.DedicatedTotal)}" : "";
            meters.Add((gi == 0 ? "GPU" : "GP" + gi, [(g.Util / 100, Purple)], $"{g.Util:0}%{mem}", g.Temp));
            gi++;
        }
        int textW = meters.Max(m => Screen.TextWidth(m.Text));
        // GPU temperature column; every row keeps its width so all bars still end in one column
        bool gpuTemps = meters.Any(m => !double.IsNaN(m.Temp));
        int ly = y, lyEnd = y + rows - (two ? 0 : 1);
        foreach (var (label, segs, text, temp) in meters)
        {
            if (ly >= lyEnd) break;
            var tail = gpuTemps ? (double.IsNaN(temp) ? "" : Celsius(temp), TempColor(temp), 5) : ("", -1, 0);
            DrawMeter(0, ly++, lw, label, segs, text, textW, tail);
        }

        // right: tasks, handles, uptime, disk & network, host
        int running = f.Procs.Items.Count(IsRunning);
        double rd = s.Disks.Sum(d => d.ReadBps), wr = s.Disks.Sum(d => d.WriteBps);
        double act = s.Disks.Count > 0 ? s.Disks.Max(d => d.Active) : double.NaN;
        double rx = s.Nets.Sum(n => n.RecvBps), tx = s.Nets.Sum(n => n.SendBps);
        List<(string, Style)[]> lines =
        [
            [("Задачі: ", Lbl), (N(s.Processes), Val), (", ", Def), (N(s.Threads), Val), (" потоків; ", Def),
                (N(running), new Style(Green, -1, true)), (" активних", Def)],
            [("Дескриптори: ", Lbl), (N(s.Handles), Val), ("   Черга ЦП: ", Lbl),
                (double.IsNaN(s.QueueLength) ? "—" : s.QueueLength.ToString("0", Inv), Val)],
            [("Час роботи: ", Lbl), (Duration(s.Uptime), Val), ("   Частота: ", Lbl), (Ghz(s.FreqMhz), Val)],
            [("Диск", Lbl), (double.IsNaN(act) ? ": " : $" {act:0}%: ", Lbl), ("ч ", DimS), (Rate(rd) + "/с", Val), (" з ", DimS), (Rate(wr) + "/с", Val),
                ("   Мережа: ", Lbl), ("↓ ", DimS), (Rate(rx) + "/с", Val), (" ↑ ", DimS), (Rate(tx) + "/с", Val)],
            [(_host, Val), (" · ", DimS), (f.Time.ToString("HH:mm:ss"), Val), (" · ", DimS),
                _admin ? ("адміністратор", new Style(Yellow)) : ("без прав адміністратора", DimS),
                _paused ? ("  ⏸ ПАУЗА", new Style(Red, -1, true)) : ("", Def)],
        ];
        if (two)
        {
            int rx0 = lw + 2;
            for (int i = 0; i < lines.Count && i < rows; i++) Rich(rx0, y + i, W, lines[i]);
        }
        else if (ly < y + rows)
        {
            Rich(1, ly, W, ("Задачі: ", Lbl), (N(s.Processes), Val), (", ", Def), (N(s.Threads), Val), (" пот.; ", Def),
                (N(running), new Style(Green, -1, true)), (" актив.", Def), ("   Час роботи: ", Lbl), (Duration(s.Uptime), Val),
                _paused ? ("  ⏸ ПАУЗА", new Style(Red, -1, true)) : ("", Def));
        }
    }

    private int Rich(int x, int y, int maxX, params (string Text, Style St)[] parts)
    {
        foreach (var (t, st) in parts)
        {
            if (x >= maxX) break;
            x = _scr.Put(x, y, t, st, maxX - x);
        }
        return x;
    }

    private static int Grad(double v)
    {
        v = Math.Clamp(v, 0, 100) / 100;
        (int r1, int g1, int b1, int r2, int g2, int b2, double t) = v < 0.5
            ? (0x5F, 0xD7, 0x5F, 0xFF, 0xD7, 0x5F, v * 2)
            : (0xFF, 0xD7, 0x5F, 0xFF, 0x5F, 0x5F, (v - 0.5) * 2);
        int r = (int)(r1 + (r2 - r1) * t), g = (int)(g1 + (g2 - g1) * t), b = (int)(b1 + (b2 - b1) * t);
        return (r << 16) | (g << 8) | b;
    }

    private const string Spark = " ▁▂▃▄▅▆▇█";

    private void DrawGraphs(Frame f, int y, int rows)
    {
        int W = _scr.W;
        const int labelW = 8, legendW = 18;
        int gw = W - labelW - legendW - 1;
        if (gw < 10) return;
        var series = GraphSeries(f, gw);
        for (int r = 0; r < rows && r < series.Count; r++)
        {
            var (label, data, min, scale, color, legend) = series[r];
            int yy = y + r;
            _scr.PutPadded(0, yy, " " + label, Lbl, labelW);
            int n = Math.Min(gw, data.Length);
            double max = scale > 0 ? scale : Math.Max(64 * 1024, n > 0 ? data.Skip(data.Length - n).Max() : 0);
            for (int i = 0; i < gw; i++)
            {
                int di = data.Length - gw + i;
                if (di < 0 || double.IsNaN(data[di])) continue; // no sample yet: leave the cell empty
                double pct = Math.Clamp((data[di] - min) / (max - min) * 100, 0, 100);
                int level = pct <= 0 ? 0 : Math.Clamp((int)Math.Round(pct / 100 * 8), 1, 8);
                _scr.Put(labelW + i, yy, Spark[level].ToString(), new Style(color(pct)));
            }
            _scr.PutPadded(labelW + gw + 1, yy, legend, Val, legendW);
        }
    }

    /// <summary>History rows in priority order: as many as fit are shown. Min/Max: value range (Max 0 = auto).</summary>
    private static List<(string Label, double[] Data, double Min, double Max, Func<double, int> Color, string Legend)> GraphSeries(Frame f, int gw)
    {
        var series = new List<(string, double[], double, double, Func<double, int>, string)>
        {
            ("ЦП", f.CpuHistory, 0, 100, Grad, $"{Pct(f.Sys.CpuTotal)}%  пам {Pct(f.MemHistory.LastOrDefault())}%"),
        };
        if (HasTemp)
        {
            var seen = f.TempHistory.Skip(Math.Max(0, f.TempHistory.Length - gw)).Where(t => t > 0).ToList(); // RingBuffer stores a missing reading as 0
            string peak = seen.Count > 0 ? $"  макс {Celsius(seen.Max())}" : "";
            series.Add(("Темп", f.TempHistory, 30, 100, Grad, Celsius(f.Sys.CpuTemp) + peak));
        }
        var net = f.NetRxHistory.Zip(f.NetTxHistory, (a, b) => a + b).ToArray();
        series.Add(("Мережа", net, 0, 0, _ => Cyan, $"↓{Rate(f.NetRxHistory.LastOrDefault())} ↑{Rate(f.NetTxHistory.LastOrDefault())}"));
        series.Add(("Диск", f.DiskHistory, 0, 0, _ => Orange, Rate(f.DiskHistory.LastOrDefault()) + "/с"));
        return series;
    }

    // ───────────── table ─────────────
    private List<Column> VisibleColumns(Frame f)
    {
        int W = _scr.W;
        bool gpu = f.Sys.Gpus.Count > 0;
        var cols = Columns.All.Where(c => c.Id != ColId.Gpu || gpu).ToList();
        ColId[] drop = [ColId.Io, ColId.Pri, ColId.Private, ColId.Gpu, ColId.Threads, ColId.State, ColId.Mem, ColId.Time, ColId.User];
        int di = 0;
        while (cols.Where(c => c.Id != ColId.Command).Sum(c => c.Width + 1) + 16 > W && di < drop.Length)
        {
            var d = drop[di++];
            cols.RemoveAll(c => c.Id == d);
        }
        return cols;
    }

    private void DrawTable(Frame f, int y0, int yEnd)
    {
        int W = _scr.W;
        var cols = VisibleColumns(f);
        var hdr = new Style(HdrFg, HdrBg, true);
        var hdrSorted = new Style(HdrFg, HdrSortBg, true);
        _tableHeaderY = y0;
        _headerHits.Clear();
        _scr.Fill(0, y0, W, hdr);
        int x = 0;
        foreach (var c in cols)
        {
            int w = c.Id == ColId.Command ? W - x : c.Width;
            string t = c.Title;
            if (c.Id == _sort && Screen.TextWidth(t) < w) t += _desc ? "▼" : "▲";
            _scr.PutPadded(x, y0, t, c.Id == _sort ? hdrSorted : hdr, Math.Min(w, Math.Max(Screen.TextWidth(t), c.Id == ColId.Command ? 0 : w)), c.Right);
            _headerHits.Add((x, x + Math.Max(w, 1), c.Id));
            if (c.Id == ColId.Command)
            {
                var tags = new List<string>();
                if (_tree) tags.Add("дерево");
                if (_filter.Length > 0) tags.Add("фільтр: " + _filter);
                if (_onlyUser != null) tags.Add("лише " + ShortUser(_onlyUser));
                if (_pids != null) tags.Add("PID: " + string.Join(",", _pids));
                if (_tagged.Count > 0) tags.Add($"позначено: {_tagged.Count}");
                if (_paused) tags.Add("ПАУЗА");
                if (tags.Count > 0)
                    _scr.Put(x + Screen.TextWidth(t) + 2, y0, "[" + string.Join(" · ", tags) + "]", new Style(HdrFg, HdrBg, false), W - x - Screen.TextWidth(t) - 2);
            }
            x += w + 1;
        }

        _rowsY = y0 + 1;
        _page = Math.Max(1, yEnd - _rowsY);
        EnsureVisible();
        if (_rows.Count == 0)
        {
            _scr.Put(1, _rowsY, _filter.Length > 0 ? $"Немає процесів, що відповідають фільтру «{_filter}»" : "Немає процесів", DimS);
            return;
        }
        for (int i = 0; i < _page && _top + i < _rows.Count; i++)
            DrawRow(f, cols, _rows[_top + i], _rowsY + i, _top + i == _selIndex);
    }

    private void DrawRow(Frame f, List<Column> cols, Row row, int y, bool sel)
    {
        int W = _scr.W;
        var p = row.P;
        bool tag = _tagged.Contains(p.Key);
        Style S(int fg, bool bold = false) => sel ? new Style(SelFg, SelBg, bold) : new Style(tag ? Yellow : fg, -1, bold || tag);
        if (sel) _scr.Fill(0, y, W, new Style(SelFg, SelBg));
        int x = 0;
        foreach (var c in cols)
        {
            int w = c.Id == ColId.Command ? W - x : c.Width;
            switch (c.Id)
            {
                case ColId.Pid: _scr.PutPadded(x, y, p.Pid.ToString(), S(-1), w, true); break;
                case ColId.User:
                {
                    string? u = ShortUser(p.Static.User);
                    _scr.PutPadded(x, y, u ?? "—", S(IsServiceUser(u) ? Dim : -1), w);
                    break;
                }
                case ColId.Pri:
                    _scr.PutPadded(x, y, p.BasePriority.ToString(), S(p.BasePriority == 8 ? Dim : p.BasePriority > 8 ? Red : Blue), w, true);
                    break;
                case ColId.Threads: _scr.PutPadded(x, y, p.Threads.ToString(), S(-1), w, true); break;
                case ColId.Private: SizeCell(x, y, w, p.PrivateBytes, S); break;
                case ColId.Ws: SizeCell(x, y, w, p.WorkingSet, S); break;
                case ColId.State:
                {
                    char st = StateChar(p);
                    var style = st switch { 'R' => S(Green, true), 'T' => S(Magenta, true), 'H' => S(Red, true), _ => S(Dim) };
                    _scr.PutPadded(x, y, st.ToString(), style, w);
                    break;
                }
                case ColId.Cpu: PctCell(x, y, w, p.Cpu, S); break;
                case ColId.Mem:
                {
                    double m = f.Sys.MemTotal > 0 ? 100.0 * p.WorkingSet / f.Sys.MemTotal : 0;
                    _scr.PutPadded(x, y, Pct(m), S(m < 0.05 ? Dim : -1), w, true);
                    break;
                }
                case ColId.Gpu: PctCell(x, y, w, p.Gpu, S); break;
                case ColId.Io:
                {
                    double io = p.IoReadPerSec + p.IoWritePerSec;
                    _scr.PutPadded(x, y, Rate(io), S(io < 0.5 ? Dim : io >= 10 * 1024 * 1024 ? Orange : -1), w, true);
                    break;
                }
                case ColId.Time:
                    _scr.PutPadded(x, y, TimePlus(p.CpuTimeSec), S(p.CpuTimeSec >= 3600 ? Cyan : -1), w, true);
                    break;
                case ColId.Command: DrawCommand(x, y, w, row, S); break;
            }
            x += w + 1;
        }
    }

    private void SizeCell(int x, int y, int w, long bytes, Func<int, bool, Style> S)
    {
        const double M100 = 100.0 * 1024 * 1024, G1 = 1024.0 * 1024 * 1024;
        var st = bytes >= G1 ? S(Green, true) : bytes >= M100 ? S(Cyan, false) : S(-1, false);
        _scr.PutPadded(x, y, Size(bytes), st, w, true);
    }

    private void PctCell(int x, int y, int w, double v, Func<int, bool, Style> S)
    {
        var st = v < 0.05 ? S(Dim, false) : v < 5 ? S(-1, false) : v < 25 ? S(Yellow, false) : S(Red, true);
        _scr.PutPadded(x, y, Pct(v), st, w, true);
    }

    private void DrawCommand(int x, int y, int w, Row row, Func<int, bool, Style> S)
    {
        var p = row.P;
        int end = x + w, cx = x;
        if (row.Prefix.Length > 0) cx = _scr.Put(cx, y, row.Prefix, S(Dim, false), end - cx);
        var (dir, name, args) = SplitCommand(p, _cmd);
        cx = _scr.Put(cx, y, dir, S(Dim, false), end - cx);
        int nameColor = p.Suspended ? Magenta : p.Window is { Hung: true } ? Red : -1;
        cx = _scr.Put(cx, y, name, S(nameColor, !p.Static.IsWindowsComponent), end - cx);
        _scr.Put(cx, y, args, S(Gray, false), end - cx);
    }

    // ───────────── footer ─────────────
    private void DrawFooter(int y)
    {
        int W = _scr.W;
        _footerHits.Clear();
        _scr.Fill(0, y, W, Def);
        switch (_mode)
        {
            case Mode.Search:
            {
                bool found = _search.Length == 0 || (Selected is { } r && SearchMatch(r.P, _search));
                int x = Rich(0, y, W, ("Пошук: ", Lbl), (_search, new Style(found ? -1 : Red, -1, true)), ("▏", Lbl));
                Rich(Math.Max(x + 2, W - 40), y, W, ("F3/↓ далі  ↑ назад  Enter/Esc готово", DimS));
                return;
            }
            case Mode.Filter:
            {
                int x = Rich(0, y, W, ("Фільтр: ", Lbl), (_filter, Val), ("▏", Lbl));
                Rich(Math.Max(x + 2, W - 44), y, W, ($"{_rows.Count} збігів   Enter застосувати  Esc скинути", DimS));
                return;
            }
            case Mode.Confirm:
            {
                int x = Rich(0, y, W, (_confirmText + " ", new Style(_confirmText.StartsWith('⚠') ? Red : Yellow, -1, true)));
                Rich(x + 1, y, W, (_confirmHint, Lbl));
                return;
            }
        }
        if (_msg is { } m)
        {
            Rich(0, y, W, (m.Text, new Style(m.Error ? Red : Green, -1, true)));
            return;
        }
        var keys = new (string Key, string Label, Action Act)[]
        {
            ("F1", "Довідка", OpenHelp), ("F3", "Пошук", StartSearch), ("F4", "Фільтр", StartFilter),
            ("F5", _tree ? "Список" : "Дерево", ToggleTree), ("F6", "Сорт", OpenSortMenu), ("F7", "Пріор+", () => ChangePriority(+1)),
            ("F8", "Пріор−", () => ChangePriority(-1)), ("F9", "Завершити", AskKill), ("F10", "Вихід", () => _quit = true),
        };
        var keySt = new Style(-1, -1, true);
        var lblSt = new Style(HdrFg, Cyan);
        int pad = 7;
        int Need() => keys.Sum(k => k.Key.Length + Math.Max(k.Label.Length + 1, pad));
        if (Need() > W) pad = 0;
        // Still too narrow: drop the less important keys rather than F10.
        foreach (var drop in new[] { "F8", "F7", "F6", "F3" })
            if (Need() > W) keys = keys.Where(k => k.Key != drop).ToArray();
        int cx = 0;
        foreach (var (k, l, act) in keys)
        {
            int start = cx;
            string label = l.PadRight(Math.Max(l.Length + 1, pad));
            if (cx + k.Length + Screen.TextWidth(label) > W) break;
            cx = _scr.Put(cx, y, k, keySt);
            cx = _scr.Put(cx, y, label, lblSt);
            _footerHits.Add((start, cx, act));
        }
        string pos = _rows.Count > 0 ? $"{_selIndex + 1}/{_rows.Count}" : "0/0";
        if (cx + pos.Length + 2 <= W) _scr.Put(W - pos.Length - 1, y, pos, DimS);
    }

    // ───────────── popups ─────────────
    private void Box(int x, int y, int w, int h, string title)
    {
        var bg = new Style(PopFg, PopBg);
        var br = new Style(PopBorder, PopBg);
        for (int r = 0; r < h; r++) _scr.Fill(x, y + r, w, bg);
        _scr.Put(x, y, "┌" + new string('─', w - 2) + "┐", br);
        for (int r = 1; r < h - 1; r++) { _scr.Put(x, y + r, "│", br); _scr.Put(x + w - 1, y + r, "│", br); }
        _scr.Put(x, y + h - 1, "└" + new string('─', w - 2) + "┘", br);
        if (title.Length > 0)
        {
            string t = " " + Screen.Truncate(title, w - 6) + " ";
            _scr.Put(x + (w - Screen.TextWidth(t)) / 2, y, t, new Style(PopBorder, PopBg, true));
        }
        _popup = (x, y, w, h);
    }

    private void DrawLines(int x, int y, int w, int h, List<(string Text, Style St)[]> lines, string title)
    {
        int maxScroll = Math.Max(0, lines.Count - (h - 2));
        _popupScroll = Math.Clamp(_popupScroll, 0, maxScroll);
        Box(x, y, w, h, title);
        for (int i = 0; i < h - 2 && _popupScroll + i < lines.Count; i++)
        {
            int cx = x + 2;
            foreach (var (t, st) in lines[_popupScroll + i])
                cx = _scr.Put(cx, y + 1 + i, t, st, x + w - 2 - cx);
        }
        if (maxScroll > 0)
        {
            string s = $" {_popupScroll + 1}–{Math.Min(lines.Count, _popupScroll + h - 2)} з {lines.Count} ↑↓ ";
            _scr.Put(x + w - Screen.TextWidth(s) - 2, y + h - 1, s, new Style(PopBorder, PopBg));
        }
    }

    private static readonly (string Keys, string Text)[] HelpText =
    [
        ("", "Навігація"),
        ("↑ ↓ PgUp PgDn Home End", "рух по списку; коліщатко миші — прокрутка"),
        ("Enter, e, подвійний клік", "деталі процесу"),
        ("Права кнопка миші", "меню дій над процесом"),
        ("", "Вигляд"),
        ("F5, t", "дерево процесів ↔ плоский список"),
        ("← → + - *", "згорнути / розгорнути гілку дерева (← також до батька)"),
        ("F6, < >", "сортування (або клік по заголовку колонки; повторний — обернути)"),
        ("P  M  T  N", "сортувати за ЦП / пам'яттю / часом ЦП / PID"),
        ("I", "обернути порядок сортування"),
        ("p", "команда: ім'я + аргументи → повний шлях → лише ім'я"),
        ("u", "лише мої процеси ↔ усі"),
        ("g   1", "графіки історії;  окремі ядра ЦП ↔ лише середнє"),
        ("z", "пауза оновлення"),
        ("", "Пошук і фільтр"),
        ("F3, /", "пошук за іменем і командним рядком (F3 — наступний збіг)"),
        ("F4, \\", "фільтр: ім'я, PID, команда, користувач, опис, вікно (Esc — скинути)"),
        ("", "Дії (над позначеними процесами, а якщо їх немає — над вибраним)"),
        ("Пробіл   c   U", "позначити;  позначити з дочірніми;  зняти всі позначки"),
        ("F9, k, Del", "завершити (у запиті: y — так, t — разом із дочірніми)"),
        ("F7, ]   F8, [", "підвищити / знизити клас пріоритету"),
        ("s", "призупинити / відновити"),
        ("w   o", "перейти до вікна процесу;  відкрити розташування файлу"),
        ("Ctrl+L", "перемалювати екран"),
        ("F10, q, Ctrl+C", "вихід"),
        ("", "Колонки"),
        ("С (стан)", "R — працює, S — очікує, T — призупинений, H — вікно не відповідає"),
        ("Пр", "базовий пріоритет: 4 низький, 6, 8 звичайний, 10, 13 високий, 24 реального часу"),
        ("Приват / Робочий", "приватна пам'ять (commit) / робочий набір (RES); Пам% — від усієї ОЗП"),
        ("ЦП%", "частка всього процесора (як у диспетчері завдань), а не одного ядра"),
        ("", "Лічильники"),
        ("Пам", "зелене — використовується, оранжеве — змінена, синє — резервна (кеш)"),
        ("Вид", "виділена пам'ять (commit) / межа"),
        ("ЦП (смуги)", "зелене — користувацький режим, червоне — ядро"),
        ("Тем / Темп", "температура процесора, °C; є, лише коли датчик читається без драйвера"),
    ];

    private void DrawHelp()
    {
        int W = _scr.W, H = _scr.H;
        int w = Math.Min(W - 2, 108), h = Math.Min(H - 2, HelpText.Length + 2);
        int kw = Math.Min(29, w / 3);
        var lines = HelpText.Select(l => l.Keys.Length == 0 && l.Text.Length > 0
            ? new[] { (l.Text, new Style(Yellow, PopBg, true)) }
            : new[] { (("  " + l.Keys).PadRight(kw), new Style(Cyan, PopBg, true)), (l.Text, new Style(PopFg, PopBg)) }).ToList();
        DrawLines((W - w) / 2, (H - h) / 2, w, h, lines, "ttop — довідка (будь-яка клавіша — закрити)");
    }

    private void DrawDetails(Frame f)
    {
        var p = f.Procs.Items.FirstOrDefault(x => x.Key == _detailsKey) ?? _detailsLast;
        if (p == null) { _mode = Mode.Normal; return; }
        bool alive = f.Procs.Items.Any(x => x.Key == _detailsKey);
        _detailsLast = p;
        var st = p.Static;
        var parent = f.Procs.Items.FirstOrDefault(x => x.Pid == p.ParentPid && x.StartTime <= p.StartTime);
        int W = _scr.W, H = _scr.H;
        int w = Math.Min(W - 2, 110);
        const int lw = 26;
        int vw = w - lw - 4;
        var kv = new List<(string, string?)>
        {
            ("Ім'я", p.Name + (alive ? "" : "  (завершився)")),
            ("PID", p.Pid.ToString()),
            ("Батьківський процес", parent != null ? $"{parent.Name} ({parent.Pid})" : $"{p.ParentPid} (не працює)"),
            ("Користувач", st.User),
            ("Стан", StateChar(p) switch { 'T' => "призупинений", 'H' => "вікно не відповідає", 'R' => "працює", _ => "очікує" }),
            ("Опис", st.Description),
            ("Виробник", st.Company),
            ("Версія", st.Version),
            ("Шлях", st.Path),
            ("Командний рядок", st.CommandLine),
            ("Архітектура", st.Arch.Length > 0 ? st.Arch : null),
            ("Цілісність", st.Integrity),
            ("Підвищені права", st.Elevated is { } el ? (el ? "так" : "ні") : null),
            ("Запущено", p.StartTime.Year > 1601 ? p.StartTime.ToString("dd.MM.yyyy HH:mm:ss") : null),
            ("ЦП / час ЦП", $"{Pct(p.Cpu)}%  /  {TimePlus(p.CpuTimeSec)}"),
            ("Пріоритет", $"{Prio[PrioIndex(p.BasePriority)].Name} ({p.BasePriority})"),
            ("Потоки / дескриптори", $"{N(p.Threads)} / {N(p.Handles)}"),
            ("GDI / USER об'єкти", p.Gdi + p.UserObjects > 0 ? $"{p.Gdi} / {p.UserObjects}" : null),
            ("Робочий набір (пік)", $"{Size(p.WorkingSet)} ({Size(p.PeakWorkingSet)})"),
            ("Приватний робочий набір", Size(p.PrivateWs)),
            ("Приватна пам'ять (пік)", $"{Size(p.PrivateBytes)} ({Size(p.PeakPrivateBytes)})"),
            ("Віртуальна пам'ять", Size(p.VirtualSize)),
            ("Пули: вивант. / невивант.", $"{Size(p.PagedPool)} / {Size(p.NonPagedPool)}"),
            ("Помилки сторінок", $"{N(p.PageFaults)} (зараз {p.PageFaultsPerSec:0}/с, жорстких {p.HardFaultsPerSec:0}/с)"),
            ("I/O читання", $"{Rate(p.IoReadPerSec)}/с, усього {Size(p.IoReadTotal)}"),
            ("I/O запис", $"{Rate(p.IoWritePerSec)}/с, усього {Size(p.IoWriteTotal)}"),
            ("I/O інше", $"{Rate(p.IoOtherPerSec)}/с, усього {Size(p.IoOtherTotal)}"),
            ("Перемикання контексту", $"{p.CtxSwitchesPerSec:0}/с"),
            ("GPU", p.Gpu > 0 || p.GpuDedicated > 0 ? $"{Pct(p.Gpu)}%, пам'ять {Size(p.GpuDedicated)}" : null),
            ("Вікно", p.Window is { } win ? win.Title + (win.Hung ? "  (не відповідає)" : "") + (win.Count > 1 ? $"  (+{win.Count - 1})" : "") : null),
        };
        var lines = new List<(string, Style)[]>();
        foreach (var (k, v) in kv)
        {
            if (string.IsNullOrEmpty(v)) continue;
            var chunks = Wrap(v, vw);
            for (int i = 0; i < chunks.Count; i++)
                lines.Add([((i == 0 ? k : "").PadRight(lw), new Style(Cyan, PopBg)), (chunks[i], new Style(PopFg, PopBg, i == 0 && k == "Ім'я"))]);
        }
        int h = Math.Min(H - 2, lines.Count + 2);
        DrawLines((W - w) / 2, (H - h) / 2, w, h, lines, $"{p.Name} ({p.Pid}) — Esc закрити, k завершити");
    }

    private static List<string> Wrap(string s, int width)
    {
        var res = new List<string>();
        s = s.Replace('\n', ' ').Replace('\r', ' ');
        width = Math.Max(10, width);
        while (Screen.TextWidth(s) > width)
        {
            int cut = 0, w = 0;
            foreach (var r in s.EnumerateRunes())
            {
                int cw = Screen.Width(r.Value);
                if (w + cw > width) break;
                w += cw;
                cut += r.Utf16SequenceLength;
            }
            int space = s.LastIndexOf(' ', Math.Max(0, cut - 1), Math.Min(cut, 30));
            if (space > 0) cut = space + 1;
            res.Add(s[..cut].TrimEnd());
            s = s[cut..];
        }
        res.Add(s);
        return res;
    }

    private void DrawMenu()
    {
        var m = _menu!;
        int W = _scr.W, H = _scr.H;
        int w = Math.Min(W - 2, Math.Max(Screen.TextWidth(m.Title) + 6, m.Items.Max(i => Screen.TextWidth(i.Label)) + 4));
        int visible = Math.Min(m.Items.Count, H - 4);
        int h = visible + 2;
        int x = m.AnchorX >= 0 ? Math.Min(m.AnchorX, W - w) : (W - w) / 2;
        int y = m.AnchorY >= 0 ? Math.Min(m.AnchorY + 1, H - h - 1) : (H - h) / 2;
        x = Math.Max(0, x); y = Math.Max(0, y);
        if (m.Index < _menuScroll) _menuScroll = m.Index;
        if (m.Index >= _menuScroll + visible) _menuScroll = m.Index - visible + 1;
        Box(x, y, w, h, m.Title);
        for (int i = 0; i < visible; i++)
        {
            int idx = _menuScroll + i;
            var (label, run) = m.Items[idx];
            int yy = y + 1 + i;
            if (run == null && label.Length == 0)
            {
                _scr.Put(x, yy, "├" + new string('─', w - 2) + "┤", new Style(PopBorder, PopBg));
                continue;
            }
            bool cur = idx == m.Index;
            var st = cur ? new Style(SelFg, SelBg, true) : new Style(run == null ? Dim : PopFg, PopBg);
            _scr.Fill(x + 1, yy, w - 2, st);
            _scr.Put(x + 2, yy, label, st, w - 4);
        }
    }
}
