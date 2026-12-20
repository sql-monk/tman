using System.Globalization;

namespace TMan.Core;

/// <summary>Human-readable formatting (Ukrainian units).</summary>
public static class Fmt
{
    private static readonly string[] ByteUnits = ["Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ"];
    private static readonly string[] BitUnits = ["біт/с", "Кбіт/с", "Мбіт/с", "Гбіт/с", "Тбіт/с"];
    public static CultureInfo Culture { get; } = CultureInfo.CurrentCulture;

    public static string Bytes(double bytes, int decimals = 1)
    {
        if (double.IsNaN(bytes)) return "—";
        double v = Math.Abs(bytes);
        int u = 0;
        while (v >= 1024 && u < ByteUnits.Length - 1) { v /= 1024; u++; }
        if (bytes < 0) v = -v;
        string fmt = u == 0 || Math.Abs(v) >= 100 || decimals <= 0 ? "0" : "0." + new string('0', decimals);
        return v.ToString(fmt, Culture) + " " + ByteUnits[u];
    }

    public static string Rate(double bytesPerSec) => double.IsNaN(bytesPerSec) ? "—" : Bytes(bytesPerSec) + "/с";

    public static string Bits(double bytesPerSec)
    {
        if (double.IsNaN(bytesPerSec)) return "—";
        double v = bytesPerSec * 8;
        int u = 0;
        while (v >= 1000 && u < BitUnits.Length - 1) { v /= 1000; u++; }
        return v.ToString(v >= 100 || u == 0 ? "0" : "0.0", Culture) + " " + BitUnits[u];
    }

    public static string LinkSpeed(long bitsPerSec)
    {
        if (bitsPerSec <= 0) return "—";
        double v = bitsPerSec;
        int u = 0;
        while (v >= 1000 && u < BitUnits.Length - 1) { v /= 1000; u++; }
        return v.ToString("0.#", Culture) + " " + BitUnits[u];
    }

    public static string Percent(double p, int decimals = 0)
    {
        if (double.IsNaN(p)) return "—";
        return p.ToString(decimals == 0 ? "0" : "0." + new string('0', decimals), Culture) + "%";
    }

    public static string Number(double n) => double.IsNaN(n) ? "—" : n.ToString("N0", Culture);

    public static string Compact(double n)
    {
        if (double.IsNaN(n)) return "—";
        if (n >= 1_000_000) return (n / 1_000_000).ToString("0.0", Culture) + " млн";
        if (n >= 10_000) return (n / 1000).ToString("0.0", Culture) + " тис.";
        return n.ToString("N0", Culture);
    }

    public static string Mhz(double mhz)
    {
        if (double.IsNaN(mhz) || mhz <= 0) return "—";
        return mhz >= 1000 ? (mhz / 1000).ToString("0.00", Culture) + " ГГц" : mhz.ToString("0", Culture) + " МГц";
    }

    public static string Celsius(double c) => double.IsNaN(c) ? "—" : c.ToString("0", Culture) + " °C";

    public static string Ms(double ms)
    {
        if (double.IsNaN(ms)) return "—";
        return ms < 10 ? ms.ToString("0.0", Culture) + " мс" : ms.ToString("0", Culture) + " мс";
    }

    public static string Duration(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} д {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string CpuTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string Date(DateTime? d) => d is { } v && v.Year > 1601 ? v.ToString("dd.MM.yyyy HH:mm:ss", Culture) : "—";
}
