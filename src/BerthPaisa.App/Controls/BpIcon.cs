// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace BerthPaisa.App.Controls;

/// <summary>Stroke icon drawn from a 24×24 geometry. Colour follows the inherited text foreground.</summary>
public sealed class BpIcon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<BpIcon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<BpIcon, double>(nameof(Size), 16);
    public static readonly StyledProperty<double> StrokeWidthProperty = AvaloniaProperty.Register<BpIcon, double>(nameof(StrokeWidth), 1.75);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<BpIcon>();

    static BpIcon()
    {
        AffectsRender<BpIcon>(DataProperty, ForegroundProperty, StrokeWidthProperty);
        AffectsMeasure<BpIcon>(SizeProperty);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public double StrokeWidth { get => GetValue(StrokeWidthProperty); set => SetValue(StrokeWidthProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (Data is null || Foreground is null) return;
        var scale = Size / 24.0;
        // Screen stroke grows gently with icon size; pen thickness is expressed in geometry (24-unit) space.
        var screenWidth = StrokeWidth * Math.Sqrt(Size / 16.0);
        var pen = new Pen(Foreground, screenWidth / scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawGeometry(null, pen, Data);
    }
}
