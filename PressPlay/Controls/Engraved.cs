using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Media;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>One line of text with a thread of shadow over it, as if it was cut in the metal.</summary>
public sealed class Engraved : FrameworkElement
{
    private const FrameworkPropertyMetadataOptions Inherited = FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Engraved),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(Engraved), new FrameworkPropertyMetadata(Brushes.White, Inherited));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(Engraved), new FrameworkPropertyMetadata(12.0, Inherited | FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(Engraved), new FrameworkPropertyMetadata(FontWeights.Normal, Inherited | FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(Engraved), new FrameworkPropertyMetadata(Palette.Body, Inherited | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    private FormattedText Make(Brush brush, double width)
    {
        var text = new FormattedText(Text ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal), FontSize, brush, null,
            TextOptions.GetTextFormattingMode(this), VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        if (double.IsFinite(width)) text.MaxTextWidth = Math.Max(1, width);
        return text;
    }

    protected override Size MeasureOverride(Size available)
    {
        var text = Make(Brushes.White, double.PositiveInfinity);
        return new Size(Math.Min(available.Width, Math.Ceiling(text.WidthIncludingTrailingWhitespace)), Math.Min(available.Height, Math.Ceiling(text.Height)));
    }

    protected override void OnRender(DrawingContext c)
    {
        // A little room to spare, so rounding never trims a text that fits.
        double width = ActualWidth + 1, px = Bevel.Pixel(this);
        c.DrawText(Make(Palette.TextShadow, width), new Point(0, -px));
        c.DrawText(Make(Foreground, width), new Point(0, 0));
    }

    protected override AutomationPeer? OnCreateAutomationPeer() => null;
}
