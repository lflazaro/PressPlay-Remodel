using System.Windows;
using System.Windows.Media;

namespace PressPlay.Themes;

/// <summary>The piece that is dragged on a slider, on a switch or on a scroll bar.</summary>
public sealed class Knob : FrameworkElement
{
    public static readonly DependencyProperty IsHotProperty = DependencyProperty.Register(nameof(IsHot), typeof(bool), typeof(Knob), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsHot { get => (bool)GetValue(IsHotProperty); set => SetValue(IsHotProperty, value); }

    /// <summary>The cap of a fader instead of a round knob.</summary>
    public bool IsFader { get; set; }

    protected override void OnRender(DrawingContext c)
    {
        double px = Bevel.Pixel(this);
        c.DrawRectangle(Palette.Clear, null, new Rect(RenderSize));
        if (IsFader) Bevel.Fader(c, new Rect(0, 0, ActualWidth, ActualHeight - px), IsHot, px);
        else Bevel.Knob(c, new Point(ActualWidth / 2, ActualHeight / 2 - px / 2), Math.Min(ActualWidth, ActualHeight) / 2 - px / 2, IsHot, px);
    }
}

/// <summary>Three ridges, on what can be taken with the mouse.</summary>
public sealed class Ridges : FrameworkElement
{
    public static readonly DependencyProperty IsVerticalProperty = DependencyProperty.Register(nameof(IsVertical), typeof(bool), typeof(Ridges), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsVertical { get => (bool)GetValue(IsVerticalProperty); set => SetValue(IsVerticalProperty, value); }
    public double Length { get; set; } = 7;
    public int Count { get; set; } = 3;

    static Ridges() => IsHitTestVisibleProperty.OverrideMetadata(typeof(Ridges), new UIPropertyMetadata(false));

    protected override void OnRender(DrawingContext c)
    {
        if (ActualWidth >= (IsVertical ? Count * 3 : 3) && ActualHeight >= (IsVertical ? 3 : Count * 3))
            Bevel.Ridges(c, new Point(ActualWidth / 2, ActualHeight / 2), Count, Length, IsVertical, Bevel.Pixel(this));
    }
}

/// <summary>A small solid triangle, for lists that open and for things that unfold.</summary>
public sealed class Arrow : FrameworkElement
{
    public static readonly DependencyProperty AngleProperty = DependencyProperty.Register(nameof(Angle), typeof(double), typeof(Arrow), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 points down, 90 to the left, 180 up and 270 to the right.</summary>
    public double Angle { get => (double)GetValue(AngleProperty); set => SetValue(AngleProperty, value); }

    private static readonly Geometry Triangle = Geometry.Parse("M-3.5,-2 L3.5,-2 L0,2 Z");

    static Arrow() => IsHitTestVisibleProperty.OverrideMetadata(typeof(Arrow), new UIPropertyMetadata(false));

    protected override Size MeasureOverride(Size available) => new(8, 8);

    protected override void OnRender(DrawingContext c)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        foreach (var (brush, down) in new[] { (Palette.TextShadow, 1.0), (Palette.Text, 0.0) })
        {
            c.PushTransform(new TranslateTransform(center.X, center.Y + down));
            c.PushTransform(new RotateTransform(Angle));
            c.DrawGeometry(brush, null, Triangle);
            c.Pop();
            c.Pop();
        }
    }
}
