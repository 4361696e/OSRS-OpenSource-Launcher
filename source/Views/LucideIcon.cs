using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace OSRSLauncher.Views;

/// <summary>
/// Draws a Lucide-style 24x24 stroke icon (ISC licence) from a geometry resource, scaled to Width/Height.
/// Usage: &lt;v:LucideIcon Data="{StaticResource IconEye}" Width="18" Height="18" /&gt;
/// </summary>
public class LucideIcon : Viewbox
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<LucideIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<LucideIcon, IBrush?>(nameof(Stroke));

    private readonly Path _path = new()
    {
        StrokeThickness = 2,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
    };

    public LucideIcon()
    {
        Stretch = Stretch.Uniform;
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(_path);
        Child = canvas;
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty) _path.Data = Data;
        else if (change.Property == StrokeProperty) _path.Stroke = Stroke;
    }
}
