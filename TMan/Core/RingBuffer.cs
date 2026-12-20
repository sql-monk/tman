namespace TMan.Core;

/// <summary>Fixed-size history buffer. Index 0 is the oldest sample.</summary>
public sealed class RingBuffer
{
    private readonly double[] _data;
    private int _start;

    public RingBuffer(int capacity) => _data = new double[Math.Max(2, capacity)];

    public int Capacity => _data.Length;
    public int Count { get; private set; }
    /// <summary>Total number of samples ever added (used to scroll the chart grid).</summary>
    public long TotalAdded { get; private set; }

    public double this[int index] => _data[(_start + index) % _data.Length];

    public double Last => Count == 0 ? double.NaN : this[Count - 1];

    public void Add(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) value = 0;
        if (Count < _data.Length)
        {
            _data[(_start + Count) % _data.Length] = value;
            Count++;
        }
        else
        {
            _data[_start] = value;
            _start = (_start + 1) % _data.Length;
        }
        TotalAdded++;
    }

    public double MaxOfLast(int n)
    {
        double max = 0;
        int from = Math.Max(0, Count - n);
        for (int i = from; i < Count; i++) max = Math.Max(max, this[i]);
        return max;
    }

    public void Clear()
    {
        _start = 0;
        Count = 0;
    }
}
