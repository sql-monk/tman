using System.Runtime.InteropServices;
using static TMan.Native.NativeMethods;

namespace TMan.Native;

/// <summary>Thin wrapper around a PDH query. Counter paths are English (locale independent).</summary>
internal sealed class PdhQuery : IDisposable
{
    private IntPtr _query;

    public PdhQuery()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) _query = IntPtr.Zero;
    }

    public PdhCounter? Add(string path)
    {
        if (_query == IntPtr.Zero) return null;
        return PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var c) == 0 ? new PdhCounter(c) : null;
    }

    public bool Collect() => _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;

    public void Dispose()
    {
        if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
    }
}

internal sealed class PdhCounter
{
    private readonly IntPtr _handle;
    private IntPtr _buf;
    private int _bufSize;

    public PdhCounter(IntPtr handle) => _handle = handle;

    public double Value
    {
        get
        {
            int st = PdhGetFormattedCounterValue(_handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v);
            return st == 0 && v.CStatus <= 1 ? v.doubleValue : double.NaN;
        }
    }

    /// <summary>Reads all instances of a wildcard counter.</summary>
    public List<KeyValuePair<string, double>> Values
    {
        get
        {
            var result = new List<KeyValuePair<string, double>>();
            int size = _bufSize;
            int st = PdhGetFormattedCounterArrayW(_handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out int count, _buf);
            if (st == PDH_MORE_DATA)
            {
                if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
                _bufSize = size + 4096;
                _buf = Marshal.AllocHGlobal(_bufSize);
                size = _bufSize;
                st = PdhGetFormattedCounterArrayW(_handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, _buf);
            }
            if (st != 0) return result;
            // PDH_FMT_COUNTERVALUE_ITEM_W: LPWSTR szName (8) + PDH_FMT_COUNTERVALUE (16) = 24 bytes
            for (int i = 0; i < count; i++)
            {
                IntPtr item = _buf + i * 24;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                uint cstatus = (uint)Marshal.ReadInt32(item, 8);
                if (cstatus > 1) continue;
                double val = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                result.Add(new(name, val));
            }
            return result;
        }
    }
}
