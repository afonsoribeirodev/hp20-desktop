using Cairo;
using Gtk;
using Hp20.Core;

namespace Hp20.App;

/// <summary>Temperature, target and power over time, drawn with the colours of the GTK theme.</summary>
internal sealed class Chart : DrawingArea
{
    private static readonly Color Red = new(0.83, 0.19, 0.19);
    private static readonly Color Blue = new(0.16, 0.51, 0.89);
    private const int Left = 44, Right = 14, Top = 26, Bottom = 24;

    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);

    private readonly History _history;
    private double? _pointer;

    public bool ShowPower { get; set; } = true;

    /// <summary>Visible time in seconds, or 0 for everything.</summary>
    public int VisibleSeconds { get; set; } = 300;

    public Chart(History history)
    {
        _history = history;
        SetSizeRequest(420, 260);
        AddEvents((int)(Gdk.EventMask.PointerMotionMask | Gdk.EventMask.LeaveNotifyMask));
        MotionNotifyEvent += (_, e) => { _pointer = e.Event.X; QueueDraw(); };
        LeaveNotifyEvent += (_, _) => { _pointer = null; QueueDraw(); };
    }

    protected override bool OnDrawn(Context cr)
    {
        double width = AllocatedWidth, height = AllocatedHeight;
        var fg = StyleContext.GetColor(StyleContext.State);
        void Foreground(double alpha) => cr.SetSourceRGBA(fg.Red, fg.Green, fg.Blue, alpha);

        double plotW = width - Left - Right, plotH = height - Top - Bottom;
        if (plotW < 20 || plotH < 20)
            return true;

        var all = _history.Samples;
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

        cr.LineWidth = 1;
        cr.SelectFontFace("sans-serif", FontSlant.Normal, FontWeight.Normal);
        cr.SetFontSize(11);
        for (var v = 0.0; v <= max + 0.1; v += step)
        {
            Foreground(0.15);
            Line(cr, Left, Math.Round(Y(v)) + 0.5, Left + plotW, Math.Round(Y(v)) + 0.5);
            Foreground(0.8);
            var label = v.ToString("0");
            cr.MoveTo(Left - 6 - cr.TextExtents(label).Width, Y(v) + 4);
            cr.ShowText(label);
        }
        var timeStep = TimeStep(span / 6);
        var offset = (begin - origin).TotalSeconds;
        for (var t = Math.Ceiling(offset / timeStep) * timeStep; t <= offset + span; t += timeStep)
        {
            var x = Math.Round(Left + (t - offset) / span * plotW) + 0.5;
            Foreground(0.15);
            Line(cr, x, Top, x, Top + plotH);
            Foreground(0.8);
            var label = Clock(t);
            cr.MoveTo(x - cr.TextExtents(label).Width / 2, Top + plotH + 16);
            cr.ShowText(label);
        }

        // More points than pixels only slows drawing down.
        var stride = Math.Max(1, visible.Count / (int)plotW);
        cr.SetDash([5, 4], 0);
        Series(cr, visible, stride, Red, 1, s => s.Target, X, Y);
        cr.SetDash([], 0);
        Series(cr, visible, stride, Red, 2, s => s.Temperature, X, Y);
        if (ShowPower)
            Series(cr, visible, stride, Blue, 1.5, s => s.Power, X, Y);

        if (visible.Count > 0)
        {
            var sample = visible[^1];
            if (_pointer is { } px && px >= Left && px <= Left + plotW)
            {
                var time = begin.AddSeconds((px - Left) / plotW * span);
                sample = visible.MinBy(s => Math.Abs((s.Time - time).Ticks));
                Foreground(0.5);
                Line(cr, X(sample.Time), Top, X(sample.Time), Top + plotH);
            }
            Legend(cr, sample, Clock((sample.Time - origin).TotalSeconds), Foreground);
        }
        return true;
    }

    private void Legend(Context cr, Sample s, string clock, Action<double> foreground)
    {
        cr.SetFontSize(12);
        var x = (double)Left;
        void Item(string text)
        {
            cr.MoveTo(x, Top - 10);
            cr.ShowText(text);
            x += cr.TextExtents(text).XAdvance + 16;
        }
        foreground(0.8);
        Item(clock);
        cr.SetSourceColor(Red);
        Item($"{s.Temperature} {s.Unit}" + (s.Target is { } t ? $"  (→ {t} {s.Unit})" : ""));
        if (ShowPower)
        {
            cr.SetSourceColor(Blue);
            Item($"{s.Power} W");
        }
    }

    private static void Series(Context cr, List<Sample> samples, int stride, Color color, double width,
        Func<Sample, int?> value, Func<DateTime, double> x, Func<double, double> y)
    {
        cr.SetSourceColor(color);
        cr.LineWidth = width;
        var drawing = false;
        for (var i = 0; i < samples.Count; i++)
        {
            // Nothing is known about the time without a connection, so do not draw a line across it.
            if (i > 0 && samples[i].Time - samples[i - 1].Time > MaxGap)
                drawing = false;
            if (drawing && i % stride != 0)
                continue;
            if (value(samples[i]) is not { } v)
            {
                drawing = false;
                continue;
            }
            if (drawing) cr.LineTo(x(samples[i].Time), y(v));
            else cr.MoveTo(x(samples[i].Time), y(v));
            drawing = true;
        }
        cr.Stroke();
    }

    private static void Line(Context cr, double x1, double y1, double x2, double y2)
    {
        cr.MoveTo(x1, y1);
        cr.LineTo(x2, y2);
        cr.Stroke();
    }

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
