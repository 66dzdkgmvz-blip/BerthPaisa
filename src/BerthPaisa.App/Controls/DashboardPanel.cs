// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia;
using Avalonia.Controls;
using BerthPaisa.App.ViewModels.Dashboard;

namespace BerthPaisa.App.Controls;

/// <summary>
/// Flows dashboard widgets into rows of <see cref="Columns"/> equal columns. Each child spans 1–3 columns
/// (from its <see cref="IDashboardItem"/> data context). Rows take the height of their tallest widget.
/// Below <see cref="NarrowWidth"/> every widget takes the full width.
/// </summary>
public sealed class DashboardPanel : Panel
{
    public static readonly StyledProperty<int> ColumnsProperty = AvaloniaProperty.Register<DashboardPanel, int>(nameof(Columns), 3);
    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<DashboardPanel, double>(nameof(Spacing), 16);
    public static readonly StyledProperty<double> NarrowWidthProperty = AvaloniaProperty.Register<DashboardPanel, double>(nameof(NarrowWidth), 720);

    static DashboardPanel() => AffectsMeasure<DashboardPanel>(ColumnsProperty, SpacingProperty);

    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public double NarrowWidth { get => GetValue(NarrowWidthProperty); set => SetValue(NarrowWidthProperty, value); }

    private int SpanOf(Control c, int cols) => Math.Clamp((c.DataContext as IDashboardItem)?.Span ?? 1, 1, cols);

    private (List<List<Control>> Rows, int Cols, double ColWidth) Layout(double width)
    {
        var cols = double.IsInfinity(width) || width >= NarrowWidth ? Columns : 1;
        var w = double.IsInfinity(width) ? 1200 : width;
        var colWidth = (w - Spacing * (cols - 1)) / cols;
        var rows = new List<List<Control>>();
        var current = new List<Control>();
        var used = 0;
        foreach (var child in Children.Where(c => c.IsVisible))
        {
            var span = SpanOf(child, cols);
            if (used + span > cols && current.Count > 0) { rows.Add(current); current = []; used = 0; }
            current.Add(child);
            used += span;
        }
        if (current.Count > 0) rows.Add(current);
        return (rows, cols, colWidth);
    }

    private double WidthFor(Control c, int cols, double colWidth)
    {
        var span = SpanOf(c, cols);
        return colWidth * span + Spacing * (span - 1);
    }

    protected override Size MeasureOverride(Size available)
    {
        var (rows, cols, colWidth) = Layout(available.Width);
        double height = 0;
        foreach (var row in rows)
        {
            double rowH = 0;
            foreach (var c in row)
            {
                c.Measure(new Size(WidthFor(c, cols, colWidth), double.PositiveInfinity));
                rowH = Math.Max(rowH, c.DesiredSize.Height);
            }
            height += rowH + Spacing;
        }
        return new Size(double.IsInfinity(available.Width) ? 1200 : available.Width, Math.Max(0, height - Spacing));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (rows, cols, colWidth) = Layout(finalSize.Width);
        double y = 0;
        foreach (var row in rows)
        {
            var rowH = row.Max(c => c.DesiredSize.Height);
            double x = 0;
            foreach (var c in row)
            {
                var w = WidthFor(c, cols, colWidth);
                c.Arrange(new Rect(x, y, w, rowH));
                x += w + Spacing;
            }
            y += rowH + Spacing;
        }
        return finalSize;
    }
}
