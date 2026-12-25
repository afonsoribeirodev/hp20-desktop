using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Hp20.Core;

namespace Hp20.App;

/// <summary>Temperature, target and power over time, drawn with the text colour of the theme.</summary>
public sealed class Chart : Control
{
    private static readonly IBrush Red = new SolidColorBrush(Color.FromRgb(212, 48, 48)).ToImmutable();
    private static readonly IBrush Blue = new SolidColorBrush(Color.FromRgb(41, 130, 227)).ToImmutable();
    private const int Left = 44, Right = 14, Top = 26, Bottom = 24;

    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);

    private double? _pointer;

    public History History { get; set; } = new();

    public bool ShowPower { get; set; } = true;

    /// <summary>Visible time in seconds, or 0 for everything.</summary>
    public int VisibleSeconds { get; set; } = 300;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextElement.ForegroundProperty)
            InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        double width = Bounds.Width, height = Bounds.Height;
        double plotW = width - Left - Right, plotH = height - Top - Bottom;
        if (plotW < 20 || plotH < 20)
            return;
        // Without something painted behind it, the pointer is only noticed over the lines.
        dc.FillRectangle(Brushes.Transparent, new Rect(0, 0, width, height));

        var text = TextElement.GetForeground(this) ?? Brushes.Gray;
        var grid = new Pen(Faded(text, 0.15));

        var all = History.Samples;
        var end = all.Count > 0 ? all[^1].Time : DateTime.Now;
        var origin = all.Count > 0 ? all[0].Time : end;
        var span = VisibleSeconds > 0 ? VisibleSeconds : Math.Max((end - origin).TotalSeconds, 10);
        var begin = end.AddSeconds(-span);
        // Fill from the left until there is enough data to scroll.
        if (begin < origin)
            begin = origin;
        var visible = all.SkipWhile(s => s.Time < begin).ToList();

        var max = 50.0;
        foreach (var s in visible)
            max = Math.Max(max, Math.Max(Math.Max(s.Temperature, s.Target ?? 0), ShowPower ? s.Power : 0));
        var step = NiceStep(max * 1.05 / 5);
        max = Math.Ceiling(max * 1.05 / step) * step;

        double X(DateTime t) => Left + (t - begin).TotalSeconds / span * plotW;
        double Y(double v) => Top + plotH - v / max * plotH;

        for (var v = 0.0; v <= max + 0.1; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(grid, new Point(Left, y), new Point(Left + plotW, y));
            var label = Label(v.ToString("0"), 11, text);
            dc.DrawText(label, new Point(Left - 6 - label.Width, y - label.Height / 2));
        }
        var timeStep = TimeStep(span / 6);
        var offset = (begin - origin).TotalSeconds;
        for (var t = Math.Ceiling(offset / timeStep) * timeStep; t <= offset + span; t += timeStep)
        {
            var x = Math.Round(Left + (t - offset) / span * plotW) + 0.5;
            dc.DrawLine(grid, new Point(x, Top), new Point(x, Top + plotH));
            var label = Label(Clock(t), 11, text);
            // The last label would otherwise be cut off at the edge.
            dc.DrawText(label, new Point(Math.Min(x - label.Width / 2, width - label.Width), Top + plotH + 5));
        }

        // More points than pixels only slows drawing down.
        var stride = Math.Max(1, visible.Count / (int)plotW);
        Series(dc, visible, stride, new Pen(Red, 1, new DashStyle([5, 4], 0)), s => s.Target, X, Y);
        Series(dc, visible, stride, new Pen(Red, 2), s => s.Temperature, X, Y);
        if (ShowPower)
            Series(dc, visible, stride, new Pen(Blue, 1.5), s => s.Power, X, Y);

        if (visible.Count == 0)
            return;
        var sample = visible[^1];
        if (_pointer is { } px && px >= Left && px <= Left + plotW)
        {
            var time = begin.AddSeconds((px - Left) / plotW * span);
            sample = visible.MinBy(s => Math.Abs((s.Time - time).Ticks));
            dc.DrawLine(new Pen(Faded(text, 0.5)), new Point(X(sample.Time), Top), new Point(X(sample.Time), Top + plotH));
        }
        Legend(dc, sample, Clock((sample.Time - origin).TotalSeconds), text);
    }

    private void Legend(DrawingContext dc, Sample s, string clock, IBrush text)
    {
        var x = (double)Left;
        void Item(string value, IBrush brush)
        {
            var label = Label(value, 12, brush);
            dc.DrawText(label, new Point(x, Top - 6 - label.Height));
            x += label.Width + 16;
        }
        Item(clock, text);
        Item($"{s.Temperature} {s.Unit}" + (s.Target is { } t ? $"  (→ {t} {s.Unit})" : ""), Red);
        if (ShowPower)
            Item($"{s.Power} W", Blue);
    }

    private static void Series(DrawingContext dc, List<Sample> samples, int stride, IPen pen,
        Func<Sample, int?> value, Func<DateTime, double> x, Func<double, double> y)
    {
        var geometry = new StreamGeometry();
        using (var line = geometry.Open())
        {
            var drawing = false;
            for (var i = 0; i < samples.Count; i++)
            {
                // Nothing is known about the time without a connection, so do not draw a line across it.
                var broken = i > 0 && samples[i].Time - samples[i - 1].Time > MaxGap || value(samples[i]) == null;
                if (broken && drawing)
                {
                    line.EndFigure(false);
                    drawing = false;
                }
                if (value(samples[i]) is not { } v || drawing && i % stride != 0)
                    continue;
                var point = new Point(x(samples[i].Time), y(v));
                if (drawing) line.LineTo(point);
                else line.BeginFigure(point, false);
                drawing = true;
            }
            if (drawing)
                line.EndFigure(false);
        }
        dc.DrawGeometry(null, pen, geometry);
    }

    private FormattedText Label(string text, double size, IBrush brush) => new(text, CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this)), size, brush);

    private static IBrush Faded(IBrush brush, double opacity) =>
        brush is ISolidColorBrush solid ? new SolidColorBrush(solid.Color, opacity) : brush;

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }

    private static double NiceStep(double rough) =>
        new double[] { 10, 20, 25, 50, 100, 200 }.FirstOrDefault(s => s >= rough, 200);

    private static double TimeStep(double rough) =>
        new double[] { 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 }
            .FirstOrDefault(s => s >= rough, Math.Ceiling(rough / 3600) * 3600);
}
