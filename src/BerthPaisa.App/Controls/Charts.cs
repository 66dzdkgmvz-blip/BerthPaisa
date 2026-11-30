// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.App.Controls;

public sealed record ChartPoint(DateOnly Date, decimal Value);

/// <summary>A line series. Projections are drawn dashed so they are distinguishable without colour.</summary>
public sealed record LineSeries(string Name, IReadOnlyList<ChartPoint> Points, string BrushKey, bool Dashed = false, bool Fill = false);

public sealed record BarGroup(string Label, IReadOnlyList<decimal> Values);

public sealed record DonutSlice(string Label, decimal Value, string BrushKey);

internal static class ChartPaint
{
    public static IBrush Brush(Control c, string key, string fallback = "#888888") =>
        c.TryFindResource(key, c.ActualThemeVariant, out var r) && r is IBrush b ? b : new SolidColorBrush(Color.Parse(fallback));

    public static FormattedText Text(Control c, string s, double size, IBrush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(c.TryFindResource("ContentControlThemeFontFamily", out var f) && f is FontFamily ff ? ff : FontFamily.Default, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal),
            size, brush);

    /// <summary>Axis label precise enough to distinguish ticks: full dollars when ticks are close together.</summary>
    public static string AxisLabel(double v, double step)
    {
        var d = (decimal)v;
        if (step < 100 && Math.Abs(d) < 1_000_000m) return MoneyMath.Format(d, whole: step >= 1);
        if (step < 1000 && Math.Abs(d) >= 1000m && Math.Abs(d) < 100_000m) return MoneyMath.Format(d, whole: true);
        return Compact(d);
    }

    public static string Compact(decimal v)
    {
        var a = Math.Abs(v);
        var sign = v < 0 ? "−" : "";
        return a switch
        {
            >= 1_000_000m => $"{sign}${a / 1_000_000m:0.#}M",
            >= 10_000m => $"{sign}${a / 1_000m:0}k",
            >= 1_000m => $"{sign}${a / 1_000m:0.#}k",
            _ => $"{sign}${a:0}",
        };
    }

    /// <summary>"Nice" axis bounds and step for a value range (1-2-5 progression).</summary>
    public static (double Min, double Max, double Step) NiceScale(double min, double max, int ticks = 4)
    {
        // Money axes need a visible range: at least $10 or 5% of the magnitude, so flat lines don't produce sub-dollar ticks.
        var minRange = Math.Max(10, Math.Max(Math.Abs(min), Math.Abs(max)) * 0.05);
        if (max - min < minRange)
        {
            var nonNegative = min >= 0;
            var mid = (max + min) / 2;
            min = mid - minRange / 2;
            max = mid + minRange / 2;
            if (nonNegative && min < 0) { max -= min; min = 0; }   // don't invent negative space for non-negative data
        }
        var range = Nice(max - min, false);
        var step = Nice(range / Math.Max(1, ticks - 1), true);
        return (Math.Floor(min / step) * step, Math.Ceiling(max / step) * step, step);

        static double Nice(double x, bool round)
        {
            var exp = Math.Floor(Math.Log10(x));
            var f = x / Math.Pow(10, exp);
            var nf = round ? (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) : (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10);
            return nf * Math.Pow(10, exp);
        }
    }
}

/// <summary>Time-series line chart with optional threshold, hover readout and accessible summary.</summary>
public sealed class LineChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<LineSeries>?> SeriesProperty = AvaloniaProperty.Register<LineChart, IReadOnlyList<LineSeries>?>(nameof(Series));
    public static readonly StyledProperty<decimal?> ThresholdProperty = AvaloniaProperty.Register<LineChart, decimal?>(nameof(Threshold));
    public static readonly StyledProperty<string?> ThresholdLabelProperty = AvaloniaProperty.Register<LineChart, string?>(nameof(ThresholdLabel));
    public static readonly StyledProperty<DateOnly?> MarkerDateProperty = AvaloniaProperty.Register<LineChart, DateOnly?>(nameof(MarkerDate));

    private Point? _hover;

    static LineChart() => AffectsRender<LineChart>(SeriesProperty, ThresholdProperty, MarkerDateProperty);

    public LineChart()
    {
        MinHeight = 160;
        ClipToBounds = true;
    }

    public IReadOnlyList<LineSeries>? Series { get => GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public decimal? Threshold { get => GetValue(ThresholdProperty); set => SetValue(ThresholdProperty, value); }
    public string? ThresholdLabel { get => GetValue(ThresholdLabelProperty); set => SetValue(ThresholdLabelProperty, value); }
    /// <summary>Optional vertical marker (e.g. "today" between actual history and projection).</summary>
    public DateOnly? MarkerDate { get => GetValue(MarkerDateProperty); set => SetValue(MarkerDateProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SeriesProperty) AutomationProperties.SetName(this, Summary());
    }

    private string Summary()
    {
        if (Series is not { Count: > 0 }) return "Chart: no data";
        return "Chart. " + string.Join(". ", Series.Where(s => s.Points.Count > 0).Select(s =>
            $"{s.Name}: from {MoneyMath.Format(s.Points[0].Value)} on {s.Points[0].Date:MMM d} to {MoneyMath.Format(s.Points[^1].Value)} on {s.Points[^1].Date:MMM d}, lowest {MoneyMath.Format(s.Points.Min(p => p.Value))}"));
    }

    protected override void OnPointerMoved(PointerEventArgs e) { _hover = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { _hover = null; InvalidateVisual(); }

    public override void Render(DrawingContext ctx)
    {
        var series = Series?.Where(s => s.Points.Count > 0).ToList();
        var grid = ChartPaint.Brush(this, "Bp.Divider");
        var label = ChartPaint.Brush(this, "Bp.Text.Tertiary");
        if (series is not { Count: > 0 })
        {
            var t = ChartPaint.Text(this, "No data to chart yet", 12, label);
            ctx.DrawText(t, new Point((Bounds.Width - t.Width) / 2, (Bounds.Height - t.Height) / 2));
            return;
        }

        const double left = 56, right = 10, top = 10, bottom = 22;
        var w = Math.Max(10, Bounds.Width - left - right);
        var h = Math.Max(10, Bounds.Height - top - bottom);
        var all = series.SelectMany(s => s.Points).ToList();
        var minD = all.Min(p => p.Date.DayNumber);
        var maxD = Math.Max(minD + 1, all.Max(p => p.Date.DayNumber));
        var vals = all.Select(p => (double)p.Value).ToList();
        if (Threshold is decimal th) vals.Add((double)th);
        var (minV, maxV, step) = ChartPaint.NiceScale(vals.Min(), vals.Max());

        double X(DateOnly d) => left + (d.DayNumber - minD) / (double)(maxD - minD) * w;
        double Y(double v) => top + h - (v - minV) / (maxV - minV) * h;

        // Grid + Y labels
        var gridPen = new Pen(grid, 1);
        for (var v = minV; v <= maxV + step / 2; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            ctx.DrawLine(gridPen, new Point(left, y), new Point(left + w, y));
            var t = ChartPaint.Text(this, ChartPaint.AxisLabel(v, step), 10.5, label);
            ctx.DrawText(t, new Point(left - t.Width - 8, y - t.Height / 2));
        }
        if (minV < 0 && maxV > 0)
            ctx.DrawLine(new Pen(ChartPaint.Brush(this, "Bp.Border.Strong"), 1), new Point(left, Y(0)), new Point(left + w, Y(0)));

        // X labels: start, middle, end
        foreach (var d in new[] { DateOnly.FromDayNumber(minD), DateOnly.FromDayNumber((minD + maxD) / 2), DateOnly.FromDayNumber(maxD) })
        {
            var t = ChartPaint.Text(this, d.ToString("MMM d", CultureInfo.CurrentCulture), 10.5, label);
            var x = Math.Clamp(X(d) - t.Width / 2, left, left + w - t.Width);
            ctx.DrawText(t, new Point(x, top + h + 6));
        }

        if (Threshold is decimal thr)
        {
            var y = Y((double)thr);
            ctx.DrawLine(new Pen(ChartPaint.Brush(this, "Bp.Negative"), 1, new DashStyle([4, 4], 0)), new Point(left, y), new Point(left + w, y));
            if (ThresholdLabel is { } tl)
            {
                var t = ChartPaint.Text(this, tl, 10, ChartPaint.Brush(this, "Bp.Negative"));
                ctx.DrawText(t, new Point(left + w - t.Width - 2, y - t.Height - 2));
            }
        }
        if (MarkerDate is DateOnly md && md.DayNumber >= minD && md.DayNumber <= maxD)
        {
            var x = X(md);
            ctx.DrawLine(new Pen(ChartPaint.Brush(this, "Bp.Border.Strong"), 1, new DashStyle([2, 3], 0)), new Point(x, top), new Point(x, top + h));
            var t = ChartPaint.Text(this, "Today", 10, label);
            ctx.DrawText(t, new Point(x + 4, top));
        }

        foreach (var s in series)
        {
            var brush = ChartPaint.Brush(this, s.BrushKey);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(X(s.Points[0].Date), Y((double)s.Points[0].Value)), false);
                // Step chart: balances change at events, so hold the value until the next point.
                for (var i = 1; i < s.Points.Count; i++)
                {
                    var p = s.Points[i];
                    g.LineTo(new Point(X(p.Date), Y((double)s.Points[i - 1].Value)));
                    g.LineTo(new Point(X(p.Date), Y((double)p.Value)));
                }
                g.EndFigure(false);
            }
            if (s.Fill)
            {
                var area = new StreamGeometry();
                using (var g = area.Open())
                {
                    var baseY = Y(Math.Max(minV, 0));
                    g.BeginFigure(new Point(X(s.Points[0].Date), baseY), true);
                    g.LineTo(new Point(X(s.Points[0].Date), Y((double)s.Points[0].Value)));
                    for (var i = 1; i < s.Points.Count; i++)
                    {
                        g.LineTo(new Point(X(s.Points[i].Date), Y((double)s.Points[i - 1].Value)));
                        g.LineTo(new Point(X(s.Points[i].Date), Y((double)s.Points[i].Value)));
                    }
                    g.LineTo(new Point(X(s.Points[^1].Date), baseY));
                    g.EndFigure(true);
                }
                var color = brush is ISolidColorBrush sc ? sc.Color : Colors.Gray;
                ctx.DrawGeometry(new SolidColorBrush(Color.FromArgb(28, color.R, color.G, color.B)), null, area);
            }
            ctx.DrawGeometry(null, new Pen(brush, 2, s.Dashed ? new DashStyle([5, 4], 0) : null, PenLineCap.Round, PenLineJoin.Round), geo);
        }

        // Hover readout: nearest date on the first series.
        if (_hover is Point hp && hp.X >= left && hp.X <= left + w)
        {
            var day = minD + (int)Math.Round((hp.X - left) / w * (maxD - minD));
            var lines = series.Select(s =>
            {
                var pt = s.Points.LastOrDefault(p => p.Date.DayNumber <= day) ?? s.Points[0];
                return (s, pt);
            }).ToList();
            var x = X(DateOnly.FromDayNumber(day));
            ctx.DrawLine(new Pen(ChartPaint.Brush(this, "Bp.Text.Tertiary"), 1), new Point(x, top), new Point(x, top + h));
            var text = DateOnly.FromDayNumber(day).ToString("ddd, MMM d", CultureInfo.CurrentCulture) + "\n" +
                       string.Join("\n", lines.Select(l => $"{l.s.Name}: {MoneyMath.Format(l.pt.Value)}"));
            var ft = ChartPaint.Text(this, text, 11, ChartPaint.Brush(this, "Bp.Text"));
            var bx = x + 10 + ft.Width + 16 > left + w ? x - ft.Width - 26 : x + 10;
            var rect = new Rect(bx, top + 4, ft.Width + 16, ft.Height + 10);
            ctx.DrawRectangle(ChartPaint.Brush(this, "Bp.Surface.Raised"), new Pen(ChartPaint.Brush(this, "Bp.Border"), 1), rect, 6, 6);
            ctx.DrawText(ft, new Point(rect.X + 8, rect.Y + 5));
            foreach (var (s, pt) in lines)
                ctx.DrawEllipse(ChartPaint.Brush(this, s.BrushKey), null, new Point(x, Y((double)pt.Value)), 3.5, 3.5);
        }
    }
}

/// <summary>Grouped vertical bar chart (e.g. income vs spending by month). Series are distinguished by colour and legend order.</summary>
public sealed class BarChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<BarGroup>?> GroupsProperty = AvaloniaProperty.Register<BarChart, IReadOnlyList<BarGroup>?>(nameof(Groups));
    public static readonly StyledProperty<IReadOnlyList<string>?> SeriesBrushesProperty = AvaloniaProperty.Register<BarChart, IReadOnlyList<string>?>(nameof(SeriesBrushes));
    public static readonly StyledProperty<IReadOnlyList<string>?> SeriesNamesProperty = AvaloniaProperty.Register<BarChart, IReadOnlyList<string>?>(nameof(SeriesNames));

    private Point? _hover;

    static BarChart() => AffectsRender<BarChart>(GroupsProperty, SeriesBrushesProperty);

    public BarChart() => MinHeight = 160;

    public IReadOnlyList<BarGroup>? Groups { get => GetValue(GroupsProperty); set => SetValue(GroupsProperty, value); }
    public IReadOnlyList<string>? SeriesBrushes { get => GetValue(SeriesBrushesProperty); set => SetValue(SeriesBrushesProperty, value); }
    public IReadOnlyList<string>? SeriesNames { get => GetValue(SeriesNamesProperty); set => SetValue(SeriesNamesProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GroupsProperty || change.Property == SeriesNamesProperty)
            AutomationProperties.SetName(this, Groups is null ? "Bar chart: no data" : "Bar chart. " + string.Join("; ", Groups.Select(g =>
                $"{g.Label}: " + string.Join(", ", g.Values.Select((v, i) => $"{SeriesNames?.ElementAtOrDefault(i) ?? $"series {i + 1}"} {MoneyMath.Format(v)}")))));
    }

    protected override void OnPointerMoved(PointerEventArgs e) { _hover = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { _hover = null; InvalidateVisual(); }

    public override void Render(DrawingContext ctx)
    {
        var label = ChartPaint.Brush(this, "Bp.Text.Tertiary");
        var groups = Groups;
        if (groups is not { Count: > 0 } || groups.All(g => g.Values.All(v => v == 0)))
        {
            var t = ChartPaint.Text(this, "No data to chart yet", 12, label);
            ctx.DrawText(t, new Point((Bounds.Width - t.Width) / 2, (Bounds.Height - t.Height) / 2));
            return;
        }
        const double left = 52, right = 6, top = 8, bottom = 22;
        var w = Math.Max(10, Bounds.Width - left - right);
        var h = Math.Max(10, Bounds.Height - top - bottom);
        var values = groups.SelectMany(g => g.Values).Select(v => (double)v).Append(0).ToList();
        var (minV, maxV, step) = ChartPaint.NiceScale(values.Min(), values.Max());
        double Y(double v) => top + h - (v - minV) / (maxV - minV) * h;

        var gridPen = new Pen(ChartPaint.Brush(this, "Bp.Divider"), 1);
        for (var v = minV; v <= maxV + step / 2; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            ctx.DrawLine(gridPen, new Point(left, y), new Point(left + w, y));
            var t = ChartPaint.Text(this, ChartPaint.AxisLabel(v, step), 10.5, label);
            ctx.DrawText(t, new Point(left - t.Width - 8, y - t.Height / 2));
        }

        var n = groups[0].Values.Count;
        var slot = w / groups.Count;
        var barW = Math.Min(22, (slot * 0.7) / Math.Max(1, n));
        var brushes = Enumerable.Range(0, n).Select(i => ChartPaint.Brush(this, SeriesBrushes?.ElementAtOrDefault(i) ?? $"Bp.Chart.{i + 1}")).ToList();
        var labelEvery = Math.Max(1, (int)Math.Ceiling(groups.Count / (w / 46)));
        int? hoverIndex = _hover is Point hp && hp.X >= left ? (int)((hp.X - left) / slot) : null;

        for (var gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi];
            var cx = left + slot * gi + slot / 2;
            var x0 = cx - barW * n / 2;
            if (hoverIndex == gi) ctx.DrawRectangle(ChartPaint.Brush(this, "Bp.Surface.Hover"), null, new Rect(left + slot * gi, top, slot, h), 4, 4);
            for (var si = 0; si < g.Values.Count; si++)
            {
                var v = (double)g.Values[si];
                var y1 = Y(Math.Max(0, v));
                var y2 = Y(Math.Min(0, v));
                if (y2 - y1 < 1) continue;
                ctx.DrawRectangle(brushes[si], null, new Rect(x0 + si * barW + 1, y1, barW - 2, y2 - y1), 3, 3);
            }
            if (gi % labelEvery == 0)
            {
                var t = ChartPaint.Text(this, g.Label, 10.5, label);
                ctx.DrawText(t, new Point(cx - t.Width / 2, top + h + 6));
            }
        }

        if (hoverIndex is int hi && hi < groups.Count)
        {
            var g = groups[hi];
            var text = g.Label + "\n" + string.Join("\n", g.Values.Select((v, i) => $"{SeriesNames?.ElementAtOrDefault(i) ?? $"Series {i + 1}"}: {MoneyMath.Format(v)}"));
            var ft = ChartPaint.Text(this, text, 11, ChartPaint.Brush(this, "Bp.Text"));
            var bx = Math.Min(left + slot * hi + slot, left + w - ft.Width - 16);
            var rect = new Rect(bx, top + 4, ft.Width + 16, ft.Height + 10);
            ctx.DrawRectangle(ChartPaint.Brush(this, "Bp.Surface.Raised"), new Pen(ChartPaint.Brush(this, "Bp.Border"), 1), rect, 6, 6);
            ctx.DrawText(ft, new Point(rect.X + 8, rect.Y + 5));
        }
    }
}

/// <summary>Donut chart with a centre caption. Slices are also listed in an adjacent legend by the views.</summary>
public sealed class DonutChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<DonutSlice>?> SlicesProperty = AvaloniaProperty.Register<DonutChart, IReadOnlyList<DonutSlice>?>(nameof(Slices));
    public static readonly StyledProperty<string?> CenterTextProperty = AvaloniaProperty.Register<DonutChart, string?>(nameof(CenterText));
    public static readonly StyledProperty<string?> CenterCaptionProperty = AvaloniaProperty.Register<DonutChart, string?>(nameof(CenterCaption));

    static DonutChart() => AffectsRender<DonutChart>(SlicesProperty, CenterTextProperty, CenterCaptionProperty);

    public DonutChart() { MinHeight = 140; MinWidth = 140; }

    public IReadOnlyList<DonutSlice>? Slices { get => GetValue(SlicesProperty); set => SetValue(SlicesProperty, value); }
    public string? CenterText { get => GetValue(CenterTextProperty); set => SetValue(CenterTextProperty, value); }
    public string? CenterCaption { get => GetValue(CenterCaptionProperty); set => SetValue(CenterCaptionProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SlicesProperty)
            AutomationProperties.SetName(this, Slices is null ? "Donut chart: no data" : "Breakdown. " + string.Join("; ", Slices.Select(s => $"{s.Label} {MoneyMath.Format(s.Value)}")));
    }

    public override void Render(DrawingContext ctx)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = size / 2 - 4;
        var thickness = Math.Max(10, radius * 0.24);
        var slices = Slices?.Where(s => s.Value > 0).ToList() ?? [];
        var total = slices.Sum(s => s.Value);
        var track = ChartPaint.Brush(this, "Bp.Track");
        ctx.DrawEllipse(null, new Pen(track, thickness), center, radius - thickness / 2, radius - thickness / 2);
        if (total > 0)
        {
            var angle = -90.0;
            var gap = slices.Count > 1 ? 1.2 : 0;
            foreach (var s in slices)
            {
                var sweep = (double)(s.Value / total) * 360.0;
                if (sweep - gap > 0.3) DrawArc(ctx, center, radius - thickness / 2, angle + gap / 2, sweep - gap, new Pen(ChartPaint.Brush(this, s.BrushKey), thickness));
                angle += sweep;
            }
        }
        if (CenterText is { } ct)
        {
            var t = ChartPaint.Text(this, ct, Math.Max(12, radius * 0.24), ChartPaint.Brush(this, "Bp.Text"), bold: true);
            var cap = CenterCaption is null ? null : ChartPaint.Text(this, CenterCaption, 10.5, ChartPaint.Brush(this, "Bp.Text.Secondary"));
            var totalH = t.Height + (cap?.Height ?? 0);
            ctx.DrawText(t, new Point(center.X - t.Width / 2, center.Y - totalH / 2));
            if (cap is not null) ctx.DrawText(cap, new Point(center.X - cap.Width / 2, center.Y - totalH / 2 + t.Height));
        }
    }

    private static void DrawArc(DrawingContext ctx, Point c, double r, double startDeg, double sweepDeg, IPen pen)
    {
        double Rad(double d) => d * Math.PI / 180;
        var start = new Point(c.X + r * Math.Cos(Rad(startDeg)), c.Y + r * Math.Sin(Rad(startDeg)));
        var end = new Point(c.X + r * Math.Cos(Rad(startDeg + sweepDeg)), c.Y + r * Math.Sin(Rad(startDeg + sweepDeg)));
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(start, false);
            g.ArcTo(end, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, geo);
    }
}

/// <summary>Tiny inline trend line for tables and cards.</summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<decimal>?> ValuesProperty = AvaloniaProperty.Register<Sparkline, IReadOnlyList<decimal>?>(nameof(Values));
    public static readonly StyledProperty<string> BrushKeyProperty = AvaloniaProperty.Register<Sparkline, string>(nameof(BrushKey), "Bp.Accent");

    static Sparkline() => AffectsRender<Sparkline>(ValuesProperty, BrushKeyProperty);

    public Sparkline() { Height = 28; MinWidth = 60; }

    public IReadOnlyList<decimal>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public string BrushKey { get => GetValue(BrushKeyProperty); set => SetValue(BrushKeyProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var v = Values;
        if (v is not { Count: > 1 }) return;
        var min = (double)v.Min();
        var max = (double)v.Max();
        if (max == min) { max += 1; min -= 1; }
        var w = Bounds.Width;
        var h = Bounds.Height - 2;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            for (var i = 0; i < v.Count; i++)
            {
                var p = new Point(i / (double)(v.Count - 1) * w, 1 + h - ((double)v[i] - min) / (max - min) * h);
                if (i == 0) g.BeginFigure(p, false); else g.LineTo(p);
            }
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(ChartPaint.Brush(this, BrushKey), 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
    }
}
