using System.Windows;
using System.Windows.Media;

namespace Ferah;

public sealed class Gauge : FrameworkElement
{
    const double Start = -120, Sweep = 240, Thick = 10;

    double _level, _from, _to;
    bool _swing, _moving;
    TimeSpan _start = TimeSpan.MinValue, _last;

    static Brush Solid(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }
    static Pen Line(Brush brush, double width) { var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; pen.Freeze(); return pen; }
    static readonly Brush Accent = Solid(0x2C, 0xCF, 0xCB);
    static readonly Pen Track = Line(Solid(0x2A, 0x38, 0x3C), Thick), Filled = Line(Accent, Thick), Tick = Line(Solid(0x6F, 0x84, 0x89), 2), TickOn = Line(Accent, 2);

    public Gauge() => IsVisibleChanged += (_, _) => { if (IsVisible && (_swing || _level != _to)) Run(); else if (!IsVisible) Stop(); };

    public void MoveTo(double level)
    {
        level = Math.Clamp(level, 0, 1);
        if (!_swing && level == _to && (_moving || _level == _to)) return;
        (_from, _to, _swing) = (_level, level, false);
        Run();
    }

    public void Search()
    {
        if (_swing) return;
        (_from, _swing) = (_level, true);
        Run();
    }

    void Run()
    {
        if (!MainWindow.Animate) { Stop(); _level = _swing ? 0.5 : _to; InvalidateVisual(); return; }
        _start = TimeSpan.MinValue;
        if (_moving || !IsVisible) return;
        _moving = true;
        CompositionTarget.Rendering += Frame;
    }

    void Stop()
    {
        if (_moving) CompositionTarget.Rendering -= Frame;
        _moving = false;
    }

    void Frame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _last) return;
        _last = now;
        if (_start == TimeSpan.MinValue) _start = now;
        var t = (now - _start).TotalSeconds;
        if (_swing)
        {
            var first = Math.Clamp(_from, 0.08, 0.92);
            _level = 0.5 - 0.42 * Math.Cos(Math.Acos((0.5 - first) / 0.42) + Math.PI * t / 0.9) + (_from - first) * Math.Exp(-6 * t);
        }
        else
        {
            var part = Math.Min(1, t / 0.7);
            _level = part < 1 ? _from + (_to - _from) * (1 - Math.Pow(1 - part, 3)) : _to;
            if (part >= 1) Stop();
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var level = Math.Clamp(_level, 0, 1);
        var center = new Point(ActualWidth / 2, ActualWidth / 2);
        var radius = ActualWidth / 2 - Thick / 2;
        Point At(double part, double r)
        {
            var a = (Start + Sweep * part) * Math.PI / 180;
            return new(center.X + r * Math.Sin(a), center.Y - r * Math.Cos(a));
        }
        void Arc(Pen pen, double to)
        {
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(At(0, radius), false, false);
                g.ArcTo(At(to, radius), new(radius, radius), 0, Sweep * to > 180, SweepDirection.Clockwise, true, false);
            }
            shape.Freeze();
            dc.DrawGeometry(null, pen, shape);
        }

        Arc(Track, 1);
        if (level > 0.002) Arc(Filled, level);
        for (var i = 0; i <= 10; i++) dc.DrawLine(i / 10.0 <= level + 0.001 && level > 0.002 ? TickOn : Tick, At(i / 10.0, radius - 13), At(i / 10.0, radius - (i % 5 == 0 ? 23 : 18)));

        const double HubSize = 13, TipSize = 4.5;
        var tip = At(level, radius - 32);
        var along = tip - center;
        along.Normalize();
        var side = new Vector(-along.Y, along.X);
        var needle = new StreamGeometry();
        using (var g = needle.Open())
        {
            g.BeginFigure(center + side * (HubSize * 0.75), true, true);
            g.LineTo(tip + side * TipSize, true, true);
            g.LineTo(tip - side * TipSize, true, true);
            g.LineTo(center - side * (HubSize * 0.75), true, true);
        }
        needle.Freeze();
        dc.DrawGeometry(Accent, null, needle);
        dc.DrawEllipse(Accent, null, tip, TipSize, TipSize);
        dc.DrawEllipse(Accent, null, center, HubSize, HubSize);
    }
}
