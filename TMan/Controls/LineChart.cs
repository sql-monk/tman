using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TMan.Core;

namespace TMan.Controls;

public enum ChartFormat { None, Percent, Bytes, BytesPerSec, BitsPerSec, Mhz, Ms, Number, Celsius }

/// <summary>Global chart settings and the redraw "clock".</summary>
public static class ChartSettings
{
    public const int HistoryCapacity = 7200;

    /// <summary>How many most recent samples a chart shows.</summary>
    public static int VisiblePoints { get; set; } = 60;

    /// <summary>Changes when sampling resumes after a break: older history no longer adjoins the new samples.</summary>
    public static int Generation { get; private set; }

    public static void StartNewHistory() => Generation++;

    /// <summary>Raised after every sample so visible charts redraw.</summary>
    public static event Action? Tick;

    public static void RaiseTick() => Tick?.Invoke();
}

/// <summary>One line in a chart. Data is written on the UI thread only.</summary>
public sealed class ChartSeries
{
    public ChartSeries(Color color, bool fill = true, int capacity = ChartSettings.HistoryCapacity, double thickness = 1.3, bool dashed = false)
    {
        Color = color;
        Fill = fill;
        Data = new RingBuffer(capacity);
        Pen = new Pen(new SolidColorBrush(color), thickness) { LineJoin = PenLineJoin.Round };
        if (dashed) Pen.DashStyle = new DashStyle([3, 2], 0);
        Pen.Freeze();
        FillBrush = new SolidColorBrush(Color.FromArgb(52, color.R, color.G, color.B));
        FillBrush.Freeze();
    }

    public RingBuffer Data { get; }
    public Color Color { get; }
    public bool Fill { get; }
    public Pen Pen { get; }
    public Brush FillBrush { get; }

    private int _generation = ChartSettings.Generation;

    public void Add(double v)
    {
        if (_generation != ChartSettings.Generation)
        {
            _generation = ChartSettings.Generation;
            Data.Clear();
        }
        Data.Add(v);
    }
}

/// <summary>Lightweight real-time line/area chart rendered with StreamGeometry.</summary>
public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(IEnumerable<ChartSeries>), typeof(LineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(LineChart),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinAutoMaximumProperty = DependencyProperty.Register(
        nameof(MinAutoMaximum), typeof(double), typeof(LineChart),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Color), typeof(LineChart),
        new FrameworkPropertyMetadata(Color.FromRgb(0x4B, 0xA3, 0xE3), FrameworkPropertyMetadataOptions.AffectsRender, OnAccentChanged));

    public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
        nameof(ShowGrid), typeof(bool), typeof(LineChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(
        nameof(Format), typeof(ChartFormat), typeof(LineChart),
        new FrameworkPropertyMetadata(ChartFormat.None, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(int), typeof(LineChart),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    private Pen _framePen = null!;
    private Pen _gridPen = null!;
    private Brush _labelBrush = null!;

    public LineChart()
    {
        BuildPens(Accent);
        Loaded += (_, _) => { ChartSettings.Tick -= OnTick; ChartSettings.Tick += OnTick; };
        Unloaded += (_, _) => ChartSettings.Tick -= OnTick;
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) InvalidateVisual(); };
        SnapsToDevicePixels = true;
    }

    public IEnumerable<ChartSeries>? Series { get => (IEnumerable<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    /// <summary>Fixed maximum; NaN = auto scale.</summary>
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double MinAutoMaximum { get => (double)GetValue(MinAutoMaximumProperty); set => SetValue(MinAutoMaximumProperty, value); }
    public Color Accent { get => (Color)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public bool ShowGrid { get => (bool)GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    public ChartFormat Format { get => (ChartFormat)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    /// <summary>Visible samples; 0 = global setting.</summary>
    public int Points { get => (int)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    private static void OnAccentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((LineChart)d).BuildPens((Color)e.NewValue);

    private void BuildPens(Color c)
    {
        _framePen = new Pen(new SolidColorBrush(Color.FromArgb(150, c.R, c.G, c.B)), 1);
        _framePen.Freeze();
        _gridPen = new Pen(new SolidColorBrush(Color.FromArgb(38, c.R, c.G, c.B)), 1);
        _gridPen.Freeze();
        _labelBrush = new SolidColorBrush(Color.FromArgb(200, c.R, c.G, c.B));
        _labelBrush.Freeze();
    }

    private void OnTick()
    {
        if (IsVisible) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;

        var rect = new Rect(0.5, 0.5, w - 1, h - 1);
        dc.DrawRectangle(Brushes.Transparent, null, rect);
        dc.PushClip(new RectangleGeometry(rect));

        int n = Points > 0 ? Points : ChartSettings.VisiblePoints;
        n = Math.Max(2, n);
        var series = Series?.ToList() ?? [];

        // Scale
        double max = Maximum;
        if (double.IsNaN(max) || max <= 0)
        {
            double m = 0;
            foreach (var s in series) m = Math.Max(m, s.Data.MaxOfLast(n));
            max = NiceCeiling(Math.Max(m * 1.1, MinAutoMaximum));
        }

        // Grid (scrolls with time like the classic Task Manager)
        if (ShowGrid)
        {
            for (int i = 1; i < 10; i++)
            {
                double y = Math.Round(h * i / 10) + 0.5;
                dc.DrawLine(_gridPen, new Point(0, y), new Point(w, y));
            }
            long total = series.Count > 0 ? series[0].Data.TotalAdded : 0;
            double step = n / 10.0;
            double dx = w / (n - 1);
            double offset = (total % Math.Max(1, (long)Math.Round(step))) * dx;
            for (double x = w - offset; x > 0; x -= step * dx)
            {
                double xx = Math.Round(x) + 0.5;
                dc.DrawLine(_gridPen, new Point(xx, 0), new Point(xx, h));
            }
        }

        foreach (var s in series) DrawSeries(dc, s, n, w, h, max);

        dc.Pop();
        dc.DrawRectangle(null, _framePen, rect);

        if (Format != ChartFormat.None && h > 40)
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var ft = new FormattedText(FormatValue(max, Format), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10.5, _labelBrush, dpi);
            dc.DrawText(ft, new Point(w - ft.Width - 4, 2));
        }
    }

    private static void DrawSeries(DrawingContext dc, ChartSeries s, int n, double w, double h, double max)
    {
        var data = s.Data;
        int count = Math.Min(data.Count, n);
        if (count < 2) return;
        int first = data.Count - count;
        double dx = w / (n - 1);

        // Decimate to at most ~1 point per pixel, keeping peaks.
        int bucket = Math.Max(1, (int)Math.Floor(n / Math.Max(1, w)));
        var pts = new List<Point>(count / bucket + 2);
        for (int i = 0; i < count; i += bucket)
        {
            double v = 0;
            int end = Math.Min(count, i + bucket);
            for (int j = i; j < end; j++) v = Math.Max(v, data[first + j]);
            double x = w - (count - 1 - i) * dx;
            double y = h - Math.Clamp(v / max, 0, 1) * (h - 1);
            pts.Add(new Point(x, y));
        }
        if (pts.Count < 2) return;

        if (s.Fill)
        {
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(pts[0].X, h), true, true);
                ctx.PolyLineTo(pts, false, false);
                ctx.LineTo(new Point(pts[^1].X, h), false, false);
            }
            area.Freeze();
            dc.DrawGeometry(s.FillBrush, null, area);
        }

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, s.Pen, line);
    }

    private static double NiceCeiling(double v)
    {
        if (v <= 0) return 1;
        double pow = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1.0, 2.0, 2.5, 5.0, 10.0 })
            if (m * pow >= v) return m * pow;
        return 10 * pow;
    }

    private static string FormatValue(double v, ChartFormat f) => f switch
    {
        ChartFormat.Percent => Fmt.Percent(v),
        ChartFormat.Bytes => Fmt.Bytes(v),
        ChartFormat.BytesPerSec => Fmt.Rate(v),
        ChartFormat.BitsPerSec => Fmt.Bits(v),
        ChartFormat.Mhz => Fmt.Mhz(v),
        ChartFormat.Ms => Fmt.Ms(v),
        ChartFormat.Number => Fmt.Compact(v),
        ChartFormat.Celsius => Fmt.Celsius(v),
        _ => ""
    };
}
