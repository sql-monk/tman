using System.Reflection;
using System.Text;

namespace TTop;

public static class Program
{
    private const string Usage = """
        ttop — переглядач процесів у стилі htop/btop для Windows (частина TMan)

        Використання: ttop [параметри]

          -d, --delay N          інтервал оновлення в десятих частках секунди (як у htop), типово 15
          -t, --tree             одразу показати дерево процесів
          -s, --sort-key КОЛОНКА cpu, mem, res, private, time, pid, user, prio, threads, io, gpu, state, name
              --asc / --desc     порядок сортування
          -u, --user [ІМ'Я]      лише процеси користувача (без імені — поточного)
          -p, --pid PID[,PID…]   лише вказані процеси
          -F, --filter ТЕКСТ     початковий фільтр
          -M, --no-mouse         не перехоплювати мишу
              --dump [ШxВ]       надрукувати один кадр (типово 120x40) і вийти; з --plain — без кольорів;
                                 --keys "F4,text:svc,Enter" — спершу «натиснути» клавіші (для перевірок)
          -h, --help             ця довідка
          -V, --version          версія

        У програмі: F1 або ? — усі клавіші.
        """;

    public static int Main(string[] args)
    {
        var o = new Options();
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"після {a} потрібне значення");
                bool HasValue() => i + 1 < args.Length && !args[i + 1].StartsWith('-');
                switch (a)
                {
                    case "-d" or "--delay":
                        o.IntervalMs = Math.Clamp((int)(double.Parse(Next(), Columns.Inv) * 100), 100, 600_000);
                        break;
                    case "-t" or "--tree": o.Tree = true; break;
                    case "-s" or "--sort-key":
                    {
                        string v = Next();
                        o.Sort = Columns.Parse(v) ?? throw new ArgumentException($"невідома колонка «{v}»");
                        break;
                    }
                    case "--asc": o.SortDesc = false; break;
                    case "--desc": o.SortDesc = true; break;
                    case "-u" or "--user": o.User = HasValue() ? args[++i] : ""; break;
                    case "-p" or "--pid":
                        o.Pids = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Select(int.Parse).ToHashSet();
                        break;
                    case "-F" or "--filter": o.Filter = Next(); break;
                    case "-M" or "--no-mouse": o.Mouse = false; break;
                    case "--dump":
                    {
                        o.Dump = (120, 40);
                        if (HasValue() && args[i + 1].Split('x', 'X', '*') is [var ws, var hs] && int.TryParse(ws, out int w) && int.TryParse(hs, out int h))
                        {
                            o.Dump = (Math.Clamp(w, 20, 1000), Math.Clamp(h, 5, 500));
                            i++;
                        }
                        break;
                    }
                    case "--plain": o.DumpPlain = true; break;
                    case "--keys": o.DumpKeys = App.ParseKeys(Next()); break;
                    case "-h" or "--help" or "-?" or "/?": Print(Usage); return 0;
                    case "-V" or "--version":
                        Print("ttop " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?"));
                        return 0;
                    default: throw new ArgumentException($"невідомий параметр «{a}» (див. ttop --help)");
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            PrintError("ttop: " + ex.Message);
            return 2;
        }

        if (o.Dump is { } size) return Dump(o, size.W, size.H);

        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            PrintError("ttop: потрібна інтерактивна консоль. Для одного кадру в файл або конвеєр: ttop --dump 160x50 --plain");
            return 1;
        }

        using var sampler = new Sampler(o.IntervalMs);
        using var term = new Terminal(o.Mouse);
        sampler.Start();
        new App(o).Run(term, sampler);
        return 0;
    }

    private static int Dump(Options o, int w, int h)
    {
        using var sampler = new Sampler(o.IntervalMs);
        var frame = sampler.SampleOnce(Math.Clamp(o.IntervalMs, 300, 1000));
        Print(new App(o).RenderToText(frame, w, h, o.DumpPlain, o.DumpKeys), newline: false);
        return 0;
    }

    /// <summary>UTF-8 regardless of the console code page (Ukrainian letters survive cp866).</summary>
    private static void Print(string s, bool newline = true)
    {
        var old = Console.OutputEncoding;
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (newline) Console.Out.WriteLine(s); else Console.Out.Write(s);
            Console.Out.Flush();
        }
        finally
        {
            try { Console.OutputEncoding = old; } catch { /* no console */ }
        }
    }

    private static void PrintError(string s)
    {
        var old = Console.OutputEncoding;
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.Error.WriteLine(s);
        }
        finally
        {
            try { Console.OutputEncoding = old; } catch { /* no console */ }
        }
    }
}
