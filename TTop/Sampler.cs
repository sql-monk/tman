using TMan.Core;

namespace TTop;

/// <summary>One immutable sample of the whole system, handed from the sampler thread to the UI.</summary>
public sealed class Frame
{
    public required SystemSample Sys;
    public required ProcessSnapshot Procs;
    public required double[] CpuHistory;   // total CPU %, oldest first
    public required double[] MemHistory;   // memory in use %, oldest first
    public required double[] NetRxHistory, NetTxHistory, DiskHistory; // bytes/s
    public required double[] TempHistory;  // CPU °C, 0 where the sensor gave nothing
    public required DateTime Time;
    public required long Seq;
}

/// <summary>
/// Collects samples on a background thread so a slow PDH query never blocks the keyboard. The collectors are
/// created on that thread too: PDH + DXGI setup takes most of a second and the UI should appear at once.
/// </summary>
public sealed class Sampler : IDisposable
{
    public const int HistoryLength = 600;

    private SystemCollector? _sys;
    private ProcessCollector? _procs;
    private readonly RingBuffer _cpu = new(HistoryLength), _mem = new(HistoryLength),
        _rx = new(HistoryLength), _tx = new(HistoryLength), _disk = new(HistoryLength), _temp = new(HistoryLength);
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _stop;
    private long _seq;

    public AutoResetEvent Updated { get; } = new(false);
    public volatile Frame? Latest;
    public volatile int IntervalMs;
    public volatile bool Paused;
    public string? Error { get; private set; }

    public Sampler(int intervalMs)
    {
        IntervalMs = intervalMs;
        _thread = new Thread(Run) { IsBackground = true, Name = "ttop sampler", Priority = ThreadPriority.AboveNormal };
    }

    public void Start() => _thread.Start();

    /// <summary>Takes a sample right now (after an action such as kill or a priority change).</summary>
    public void RefreshNow() => _wake.Set();

    /// <summary>Synchronous sampling for --dump: prime, wait, sample.</summary>
    public Frame SampleOnce(int waitMs)
    {
        Init();
        Thread.Sleep(waitMs);
        return Sample();
    }

    private void Init()
    {
        _sys = new SystemCollector();   // primes CPU and PDH
        _sys.Collect();                 // primes network deltas
        _procs = new ProcessCollector();
        _procs.Collect(null);           // primes per-process CPU deltas
    }

    private void Run()
    {
        try
        {
            Init();
            // The first frame comes soon (short delta), the following ones at the normal interval.
            _wake.WaitOne(Math.Min(IntervalMs, 500));
            while (!_stop)
            {
                if (!Paused)
                {
                    Latest = Sample();
                    Updated.Set();
                }
                _wake.WaitOne(IntervalMs);
            }
        }
        catch (Exception ex) when (!_stop)
        {
            Error = ex.Message;
            Updated.Set();
        }
    }

    private Frame Sample()
    {
        var s = _sys!.Collect();
        var p = _procs!.Collect(s.GpuByPid);
        if (p.CompressedBytes > 0) s.Compressed = p.CompressedBytes;
        s.Processes = p.Items.Count;
        s.Threads = p.ThreadCount;
        s.Handles = p.HandleCount;

        _cpu.Add(s.CpuTotal);
        _mem.Add(s.MemTotal > 0 ? 100.0 * (s.MemTotal - s.MemAvail) / s.MemTotal : 0);
        _rx.Add(s.Nets.Sum(n => n.RecvBps));
        _tx.Add(s.Nets.Sum(n => n.SendBps));
        _disk.Add(s.Disks.Sum(d => d.ReadBps + d.WriteBps));
        _temp.Add(s.CpuTemp);

        return new Frame
        {
            Sys = s, Procs = p, Time = DateTime.Now, Seq = Interlocked.Increment(ref _seq),
            CpuHistory = ToArray(_cpu), MemHistory = ToArray(_mem),
            NetRxHistory = ToArray(_rx), NetTxHistory = ToArray(_tx), DiskHistory = ToArray(_disk), TempHistory = ToArray(_temp),
        };
    }

    private static double[] ToArray(RingBuffer rb)
    {
        var a = new double[rb.Count];
        for (int i = 0; i < a.Length; i++) a[i] = rb[i];
        return a;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        if (_thread.IsAlive) _thread.Join(2000);
        _procs?.Dispose();
        _sys?.Dispose();
    }
}
