using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PressPlay.Controls;

/// <summary>The logo of the program, straight from <c>PressPlay.ico</c>.</summary>
public sealed class LogoMark : FrameworkElement
{
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(LogoMark),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    private static readonly Lazy<BitmapSource> Picture = new(() =>
    {
        var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/PressPlay;component/PressPlay.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var largest = decoder.Frames.MaxBy(f => f.PixelWidth)!;
        largest.Freeze();
        return largest;
    });

    public LogoMark() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    protected override Size MeasureOverride(Size available) => new(Size, Size);

    protected override void OnRender(DrawingContext context) => context.DrawImage(Picture.Value, new Rect(0, 0, Size, Size));
}
