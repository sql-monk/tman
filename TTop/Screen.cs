using System.Globalization;
using System.Text;

namespace TTop;

/// <summary>Colour + attributes of a cell. Colours are 0xRRGGBB; -1 means the terminal's default.</summary>
public readonly record struct Style(int Fg = -1, int Bg = -1, bool Bold = false, bool Underline = false)
{
    // Not `new()`: for a struct that is the all-zero value (black on black), not the primary constructor.
    public static readonly Style Default = new(-1, -1);
    public Style WithFg(int fg) => this with { Fg = fg };
    public Style WithBg(int bg) => this with { Bg = bg };
    public Style AsBold() => this with { Bold = true };
}

/// <summary>
/// Off-screen cell grid. Each frame is drawn in full, then only rows that differ from what is on the terminal
/// are sent (inside a synchronized-update block, so there is no flicker).
/// </summary>
public sealed class Screen
{
    private const int Continuation = -1; // right half of a wide character

    private int[] _glyph = [];
    private Style[] _style = [];
    private string?[] _prevRows = [];
    public int W { get; private set; }
    public int H { get; private set; }

    public void Resize(int w, int h)
    {
        w = Math.Max(w, 1); h = Math.Max(h, 1);
        if (w == W && h == H) return;
        W = w; H = h;
        _glyph = new int[w * h];
        _style = new Style[w * h];
        _prevRows = new string?[h];
    }

    public void Invalidate() => Array.Clear(_prevRows);

    public void Clear()
    {
        Array.Fill(_glyph, ' ');
        Array.Fill(_style, Style.Default);
    }

    /// <summary>Writes text at (x, y) clipped to maxWidth cells; returns the x after the last written cell.</summary>
    public int Put(int x, int y, string? text, Style st, int maxWidth = int.MaxValue)
    {
        if (text == null || y < 0 || y >= H) return x;
        int limit = (int)Math.Min((long)x + maxWidth, W);
        foreach (var rune in text.EnumerateRunes())
        {
            int cp = rune.Value;
            int cw = Width(cp);
            if (cw == 0) continue;
            if (cp < 0x20 || cp == 0x7F) cp = ' ';
            if (x + cw > limit) break;
            if (x >= 0)
            {
                Set(x, y, cp, st);
                if (cw == 2) Set(x + 1, y, Continuation, st);
            }
            x += cw;
        }
        return x;
    }

    /// <summary>Writes text padded (or clipped) to exactly width cells.</summary>
    public void PutPadded(int x, int y, string? text, Style st, int width, bool right = false)
    {
        if (width <= 0) return;
        int tw = TextWidth(text);
        if (tw > width)
        {
            Put(x, y, Truncate(text!, width), st, width);
            return;
        }
        if (right)
        {
            Fill(x, y, width - tw, st);
            Put(x + width - tw, y, text, st, tw);
        }
        else
        {
            int end = Put(x, y, text, st, width);
            Fill(end, y, x + width - end, st);
        }
    }

    public void Fill(int x, int y, int width, Style st, char ch = ' ')
    {
        if (y < 0 || y >= H) return;
        for (int i = Math.Max(0, x); i < Math.Min(W, x + width); i++) Set(i, y, ch, st);
    }

    public void SetStyle(int x, int y, int width, Style st)
    {
        if (y < 0 || y >= H) return;
        for (int i = Math.Max(0, x); i < Math.Min(W, x + width); i++) _style[y * W + i] = st;
    }

    private void Set(int x, int y, int cp, Style st)
    {
        if ((uint)x >= (uint)W) return;
        int i = y * W + x;
        // Overwriting half of a wide glyph: blank the other half.
        if (_glyph[i] == Continuation && x > 0) _glyph[i - 1] = ' ';
        else if (cp != Continuation && x + 1 < W && _glyph[i + 1] == Continuation) _glyph[i + 1] = ' ';
        _glyph[i] = cp;
        _style[i] = st;
    }

    public string Flush(bool full)
    {
        var sb = new StringBuilder(W * 8);
        sb.Append("\x1b[?2026h");
        for (int y = 0; y < H; y++)
        {
            string row = RenderRow(y);
            if (!full && _prevRows[y] == row) continue;
            _prevRows[y] = row;
            sb.Append("\x1b[").Append(y + 1).Append(";1H").Append(row);
        }
        sb.Append("\x1b[0m\x1b[?2026l");
        return sb.ToString();
    }

    /// <summary>Plain text of the grid (for --dump).</summary>
    public string ToPlainText()
    {
        var sb = new StringBuilder();
        for (int y = 0; y < H; y++)
        {
            var line = new StringBuilder();
            for (int x = 0; x < W; x++) AppendGlyph(line, _glyph[y * W + x]);
            sb.Append(line.ToString().TrimEnd()).Append('\n');
        }
        return sb.ToString();
    }

    public string ToAnsiText()
    {
        var sb = new StringBuilder();
        for (int y = 0; y < H; y++) sb.Append(RenderRow(y)).Append("\x1b[0m\n");
        return sb.ToString();
    }

    private string RenderRow(int y)
    {
        var sb = new StringBuilder(W * 2);
        Style? cur = null;
        int baseI = y * W;
        for (int x = 0; x < W; x++)
        {
            int g = _glyph[baseI + x];
            if (g == Continuation) continue;
            var st = _style[baseI + x];
            if (cur != st)
            {
                AppendSgr(sb, st);
                cur = st;
            }
            AppendGlyph(sb, g);
        }
        return sb.ToString();
    }

    private static void AppendGlyph(StringBuilder sb, int g)
    {
        if (g == Continuation) return;
        if (g < 0x10000) sb.Append((char)g);
        else sb.Append(char.ConvertFromUtf32(g));
    }

    private static void AppendSgr(StringBuilder sb, Style st)
    {
        sb.Append("\x1b[0");
        if (st.Bold) sb.Append(";1");
        if (st.Underline) sb.Append(";4");
        if (st.Fg >= 0) sb.Append(";38;2;").Append((st.Fg >> 16) & 255).Append(';').Append((st.Fg >> 8) & 255).Append(';').Append(st.Fg & 255);
        if (st.Bg >= 0) sb.Append(";48;2;").Append((st.Bg >> 16) & 255).Append(';').Append((st.Bg >> 8) & 255).Append(';').Append(st.Bg & 255);
        sb.Append('m');
    }

    // ───────────── text width ─────────────
    public static int Width(int cp)
    {
        if (cp == 0) return 0;
        if (cp is >= 0x300 and <= 0x36F or >= 0x200B and <= 0x200F or 0xFE0F or 0xFE0E) return 0;
        var cat = CharUnicodeInfo.GetUnicodeCategory(cp);
        if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return 0;
        if (cp is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0x303E or >= 0x3041 and <= 0x33FF or >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0x9FFF or >= 0xA000 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
            or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1F64F
            or >= 0x1F900 and <= 0x1F9FF or >= 0x20000 and <= 0x3FFFD)
            return 2;
        return 1;
    }

    public static int TextWidth(string? s)
    {
        if (s == null) return 0;
        int w = 0;
        foreach (var r in s.EnumerateRunes()) w += Width(r.Value);
        return w;
    }

    /// <summary>Clips to width cells, ending with "…" when something was cut.</summary>
    public static string Truncate(string s, int width)
    {
        if (width <= 0) return "";
        if (TextWidth(s) <= width) return s;
        var sb = new StringBuilder();
        int w = 0;
        foreach (var r in s.EnumerateRunes())
        {
            int cw = Width(r.Value);
            if (w + cw > width - 1) break;
            sb.Append(r.ToString());
            w += cw;
        }
        return sb.Append('…').ToString();
    }
}
