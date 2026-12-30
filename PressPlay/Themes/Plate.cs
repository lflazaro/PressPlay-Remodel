using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PressPlay.Themes;

public enum PlateKind
{
    /// <summary>Only what the border has: a background and nothing else.</summary>
    None,
    Button, Accent, Record,

    /// <summary>A button that isn't seen until the mouse is over it.</summary>
    Quiet,
    Field, Well, Screen,
    Panel, Header, Bar, Rail, Status, Section, Card, Chip, Title, Desk,
    Popup, Tip, Row, Splash
}

/// <summary>A border painted in relief. The templates of the controls and the layout of the windows are made of these.</summary>
public sealed class Plate : Border
{
    private static DependencyProperty Register<T>(string name, T value) => DependencyProperty.Register(name, typeof(T), typeof(Plate), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty KindProperty = Register(nameof(Kind), PlateKind.Button);
    public static readonly DependencyProperty IsHotProperty = Register(nameof(IsHot), false);
    public static readonly DependencyProperty IsDownProperty = Register(nameof(IsDown), false);
    public static readonly DependencyProperty IsOnProperty = Register(nameof(IsOn), false);
    public static readonly DependencyProperty IsRoundProperty = Register(nameof(IsRound), false);

    public PlateKind Kind { get => (PlateKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    /// <summary>The mouse is over it.</summary>
    public bool IsHot { get => (bool)GetValue(IsHotProperty); set => SetValue(IsHotProperty, value); }

    /// <summary>It is being pressed.</summary>
    public bool IsDown { get => (bool)GetValue(IsDownProperty); set => SetValue(IsDownProperty, value); }

    /// <summary>It is lit, chosen or, for a field, has the keyboard.</summary>
    public bool IsOn { get => (bool)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

    /// <summary>A disc instead of a rectangle.</summary>
    public bool IsRound { get => (bool)GetValue(IsRoundProperty); set => SetValue(IsRoundProperty, value); }

    protected override void OnRender(DrawingContext c)
    {
        double px = Bevel.Pixel(this);
        var all = new Rect(RenderSize);
        var corner = CornerRadius;
        if (all.Width < 2 || all.Height < 2)
            return;
        // Something to click on where nothing is painted.
        c.DrawRectangle(Palette.Clear, null, all);
        switch (Kind)
        {
            case PlateKind.Accent when IsRound: Disc(c, all, px); break;
            case PlateKind.Button or PlateKind.Accent or PlateKind.Record or PlateKind.Quiet:
                if (IsOn && !IsDown) Bevel.Lit(c, all, corner, px);
                else if (IsDown && Kind is PlateKind.Button or PlateKind.Quiet && IsDown) Bevel.Down(c, all, corner, px);
                else if (Kind == PlateKind.Quiet && !IsHot) break;
                else
                {
                    Bevel.Raised(c, all, corner, Kind switch { PlateKind.Accent => IsHot ? Bevel.AccentHot : Bevel.Accent, PlateKind.Record => IsHot ? Bevel.RecordHot : Bevel.Record, _ => IsHot ? Bevel.ButtonHot : Bevel.Button }, px);
                    if (IsDown) Bevel.Shape(c, Palette.Shade, null, new Rect(0, 0, all.Width, all.Height - px), corner);
                }
                break;
            case PlateKind.Field when BorderThickness.Left > 0: Bevel.Field(c, all, corner, px, IsHot, IsOn); break;
            case PlateKind.Well: Bevel.Hollow(c, all, corner, Bevel.Well, px, 6); break;
            case PlateKind.Screen:
                Bevel.Hollow(c, all, corner, Bevel.Glass, px, 5);
                Bevel.Shape(c, Bevel.Shine, null, Bevel.Inset(new Rect(0, 0, all.Width, all.Height - px), px), new CornerRadius(Math.Max(0, corner.TopLeft - px)));
                break;
            case PlateKind.Panel: Bevel.Plate(c, all, corner, Bevel.Panel, px); break;
            case PlateKind.Header: Bevel.Strip(c, all, corner, Bevel.Header, px); break;
            case PlateKind.Bar: Bevel.Strip(c, all, corner, Bevel.Bar, px); break;
            case PlateKind.Section: Bevel.Strip(c, all, corner, Bevel.Section, px); break;
            case PlateKind.Status: Bevel.Strip(c, all, corner, Bevel.Status, px); break;
            case PlateKind.Title: Bevel.Strip(c, all, corner, IsOn ? Bevel.Title : Bevel.TitleAsleep, px); break;
            case PlateKind.Card: Bevel.Raised(c, all, corner, IsOn ? Bevel.CardOn : IsHot ? Bevel.Hovered : Bevel.Card, px); break;
            case PlateKind.Chip: Bevel.Raised(c, all, corner, Bevel.Chip, px); break;
            case PlateKind.Desk: c.DrawRectangle(Palette.Desk, null, all); break;
            case PlateKind.Popup: Bevel.Plate(c, all, corner, Bevel.Popup, px); break;
            case PlateKind.Splash:
                Bevel.Plate(c, all, corner, Bevel.SplashBody, px);
                Bevel.Shape(c, Bevel.Shine, null, Bevel.Inset(new Rect(0, 0, all.Width, all.Height), px), corner);
                break;
            case PlateKind.Tip:
                Bevel.Shape(c, TipLine, null, all, corner);
                Bevel.Shape(c, Bevel.Tip, null, Bevel.Inset(all, px), new CornerRadius(Math.Max(0, corner.TopLeft - px)));
                break;
            case PlateKind.Rail:
                if (IsOn) Bevel.Raised(c, all, corner, Bevel.Chosen, px, isEtched: false);
                else if (IsHot) Bevel.Raised(c, all, corner, Bevel.Hovered, px, isEtched: false);
                break;
            case PlateKind.Row:
                if (IsOn) Bevel.Raised(c, all, corner, Bevel.Chosen, px, isEtched: false);
                else if (IsHot) Bevel.Raised(c, all, corner, Bevel.Hovered, px, isEtched: false);
                else if (Background is not null) Bevel.Shape(c, Background, null, all, corner);
                break;
            default: base.OnRender(c); break;
        }
    }

    private static readonly SolidColorBrush TipLine = Palette.Make("#6D717B");
    private static readonly Brush Rim = Bevel.Down("#E9ECF1", "#5D626B"), DiscFace = Bevel.Down(("#B585FA", 0), ("#8E49EC", 0.55), ("#7630D2", 1)), DiscHot = Bevel.Down(("#CBA5FF", 0), ("#A364F8", 0.55), ("#8A42E8", 1));
    private static readonly Brush DiscShine = Bevel.Down("#B4FFFFFF", "#0CFFFFFF"), Cup = Bevel.Down("#90000000", "#24FFFFFF");

    /// <summary>The big button that plays: a metal ring with a lacquered disc, like the logo.</summary>
    private void Disc(DrawingContext c, Rect all, double px)
    {
        var center = new Point(all.Width / 2, all.Height / 2);
        double radius = Math.Min(all.Width, all.Height) / 2;
        c.DrawEllipse(Cup, null, center, radius, radius);
        c.DrawEllipse(Palette.LineStrong, null, center, radius - 2 * px, radius - 2 * px);
        c.DrawEllipse(Rim, null, center, radius - 3 * px, radius - 3 * px);
        double inner = radius - 5.5 * px;
        c.DrawEllipse(Bevel.Accent.Outline, null, center, inner, inner);
        c.DrawEllipse(IsHot ? DiscHot : DiscFace, null, center, inner - px, inner - px);
        if (IsDown) c.DrawEllipse(Palette.Shade, null, center, inner - px, inner - px);
        else c.DrawEllipse(DiscShine, null, new Point(center.X, center.Y - inner * 0.42), inner * 0.74, inner * 0.46);
    }
}

/// <summary>A cut in the plate between two groups of things.</summary>
public sealed class Groove : FrameworkElement
{
    public bool IsVertical { get; set; }

    protected override Size MeasureOverride(Size available) => IsVertical ? new Size(2, 0) : new Size(0, 2);

    protected override void OnRender(DrawingContext c) => Bevel.Groove(c, new Point(0, 0), IsVertical ? ActualHeight : ActualWidth, IsVertical, Bevel.Pixel(this));
}
