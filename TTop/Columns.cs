using System.Globalization;
using TMan.Core;

namespace TTop;

public enum ColId { Pid, User, Pri, Threads, Private, Ws, State, Cpu, Mem, Gpu, Io, Time, Command }

public sealed record Column(ColId Id, string Title, int Width, bool Right, string SortName, string Key);

/// <summary>Table columns, sorting and the compact number formats used in the table and meters.</summary>
public static class Columns
{
    public static readonly Column[] All =
    [
        new(ColId.Pid, "PID", 7, true, "PID", "pid"),
        new(ColId.User, "Користувач", 11, false, "Користувач", "user"),
        new(ColId.Pri, "Пр", 3, true, "Базовий пріоритет", "prio"),
        new(ColId.Threads, "Пот", 4, true, "Потоки", "threads"),
        new(ColId.Private, "Приват", 7, true, "Приватна пам'ять (commit)", "private"),
        new(ColId.Ws, "Робочий", 8, true, "Робочий набір (RES)", "res"),
        new(ColId.State, "С", 1, false, "Стан", "state"),
        new(ColId.Cpu, "ЦП%", 5, true, "ЦП", "cpu"),
        new(ColId.Mem, "Пам%", 5, true, "Пам'ять %", "mem"),
        new(ColId.Gpu, "GPU%", 5, true, "GPU", "gpu"),
        new(ColId.Io, "I/O/с", 6, true, "Ввід-вивід за секунду", "io"),
        new(ColId.Time, "Час ЦП", 9, true, "Час ЦП", "time"),
        new(ColId.Command, "Команда", 0, false, "Ім'я процесу", "name"),
    ];

    public static Column Get(ColId id) => All[(int)id];

    public static ColId? Parse(string s)
    {
        s = s.Trim().ToLowerInvariant();
        foreach (var c in All)
            if (c.Key == s || c.Id.ToString().ToLowerInvariant() == s) return c.Id;
        return s switch
        {
            "%cpu" or "percent_cpu" => ColId.Cpu,
            "%mem" or "percent_mem" or "rss" or "ws" => ColId.Ws,
            "time+" => ColId.Time,
            "command" or "comm" => ColId.Command,
            "priority" or "pri" => ColId.Pri,
            "nlwp" or "thr" => ColId.Threads,
            _ => null
        };
    }

    public static bool DefaultDesc(ColId id) => id is not (ColId.Pid or ColId.User or ColId.Command or ColId.State);

    public static int Compare(ColId id, ProcSample a, ProcSample b) => id switch
    {
        ColId.Pid => a.Pid.CompareTo(b.Pid),
        ColId.User => string.Compare(ShortUser(a.Static.User), ShortUser(b.Static.User), StringComparison.OrdinalIgnoreCase),
        ColId.Pri => a.BasePriority.CompareTo(b.BasePriority),
        ColId.Threads => a.Threads.CompareTo(b.Threads),
        ColId.Private => a.PrivateBytes.CompareTo(b.PrivateBytes),
        ColId.Ws or ColId.Mem => a.WorkingSet.CompareTo(b.WorkingSet),
        ColId.State => StateChar(a).CompareTo(StateChar(b)),
        ColId.Cpu => a.Cpu.CompareTo(b.Cpu),
        ColId.Gpu => a.Gpu.CompareTo(b.Gpu),
        ColId.Io => (a.IoReadPerSec + a.IoWritePerSec).CompareTo(b.IoReadPerSec + b.IoWritePerSec),
        ColId.Time => a.CpuTimeSec.CompareTo(b.CpuTimeSec),
        _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>R running, S waiting, T suspended, H window not responding.</summary>
    public static char StateChar(ProcSample p) =>
        p.Suspended ? 'T' : p.Window is { Hung: true } ? 'H' : IsRunning(p) ? 'R' : 'S';

    /// <summary>Used CPU in the last interval (at least what shows as 0.1% in the table).</summary>
    public static bool IsRunning(ProcSample p) => p.Cpu >= 0.05;

    public static string? ShortUser(string? full)
    {
        if (full == null) return null;
        int i = full.LastIndexOf('\\');
        return i >= 0 ? full[(i + 1)..] : full;
    }

    public static bool IsServiceUser(string? shortUser) =>
        shortUser is null or "SYSTEM" or "LOCAL SERVICE" or "NETWORK SERVICE"
        || shortUser.StartsWith("DWM-", StringComparison.Ordinal) || shortUser.StartsWith("UMFD-", StringComparison.Ordinal);

    // ───────────── formats ─────────────
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly NumberFormatInfo Grouped = MakeGrouped();

    private static NumberFormatInfo MakeGrouped()
    {
        var nf = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        nf.NumberGroupSeparator = " ";
        return nf;
    }

    public static string N(long n) => n.ToString("N0", Grouped);

    /// <summary>htop-style sizes: 812K, 4.21M, 512M, 1.25G, 12.5G.</summary>
    public static string Size(double bytes)
    {
        if (double.IsNaN(bytes)) return "—";
        if (bytes < 1024) return bytes.ToString("0", Inv) + "B";
        double v = bytes / 1024;
        if (v < 1000) return v.ToString("0", Inv) + "K";
        string[] units = ["M", "G", "T", "P"];
        foreach (var u in units)
        {
            v /= 1024;
            if (v < 10) return v.ToString("0.00", Inv) + u;
            if (v < 100) return v.ToString("0.0", Inv) + u;
            if (v < 1000) return v.ToString("0", Inv) + u;
        }
        return v.ToString("0", Inv) + "E";
    }

    public static string Rate(double bps) => bps < 0.5 ? "0" : Size(bps);

    public static string Pct(double v) => v >= 99.95 ? "100" : v.ToString("0.0", Inv);

    /// <summary>htop TIME+: 0:01.23, 12:34.56, 3h05:12, 123h.</summary>
    public static string TimePlus(double sec)
    {
        long cs = (long)(sec * 100);
        long totalSec = cs / 100;
        if (totalSec < 3600) return $"{totalSec / 60}:{totalSec % 60:00}.{cs % 100:00}";
        long h = totalSec / 3600;
        if (h < 100) return $"{h}h{totalSec / 60 % 60:00}:{totalSec % 60:00}";
        return $"{h}h";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} д {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";

    public static string Ghz(double mhz) =>
        double.IsNaN(mhz) || mhz <= 0 ? "—" : mhz >= 1000 ? (mhz / 1000).ToString("0.00", Inv) + " ГГц" : mhz.ToString("0", Inv) + " МГц";

    /// <summary>Splits a command line into (directory, executable name, arguments).</summary>
    public static (string Dir, string Name, string Args) SplitCommand(ProcSample p, CmdMode mode)
    {
        string? cmd = p.Static.CommandLine;
        if (mode == CmdMode.Name || string.IsNullOrWhiteSpace(cmd))
        {
            if (mode == CmdMode.Full && p.Static.Path is { } path)
            {
                int s = path.LastIndexOf('\\');
                return (path[..(s + 1)], path[(s + 1)..], "");
            }
            return ("", p.Name, "");
        }
        cmd = cmd.Trim();
        string exe, rest;
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end < 0) { exe = cmd[1..]; rest = ""; }
            else { exe = cmd[1..end]; rest = cmd[(end + 1)..]; }
        }
        else
        {
            int end = cmd.IndexOf(' ');
            if (end < 0) { exe = cmd; rest = ""; }
            else { exe = cmd[..end]; rest = cmd[end..]; }
        }
        if (exe.StartsWith(@"\??\", StringComparison.Ordinal)) exe = exe[4..];
        int sep = exe.LastIndexOfAny(['\\', '/']);
        string dir = exe[..(sep + 1)], name = exe[(sep + 1)..];
        if (name.Length == 0) name = p.Name;
        if (rest.Length > 0 && rest[0] != ' ') rest = " " + rest;
        return mode == CmdMode.Full ? (dir, name, rest) : ("", name, rest);
    }
}

public enum CmdMode { NameArgs, Full, Name }
