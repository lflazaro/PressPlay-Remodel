using PressPlay.Icons;

namespace PressPlay.Models;

/// <summary>What the graphics are called on screen and what each of their fields is for.</summary>
public static class GraphicNames
{
    public static string NameOf(GraphicKind kind) => kind switch
    {
        GraphicKind.LowerThird => "Name and role",
        GraphicKind.Location => "Place and date",
        GraphicKind.Headline => "Headline",
        GraphicKind.Ticker => "Ticker",
        GraphicKind.Quote => "Quotation",
        GraphicKind.KeyFigure => "Key figure",
        GraphicKind.BulletList => "Key points",
        GraphicKind.SourceCredit => "Picture credit",
        GraphicKind.Tag => "Tag",
        GraphicKind.Title => "Title",
        GraphicKind.Credits => "Credits",
        GraphicKind.Design => "Free design",
        _ => "Station logo"
    };

    public static IconKind IconOf(GraphicKind kind) => kind switch
    {
        GraphicKind.LowerThird => IconKind.LowerThird,
        GraphicKind.Location => IconKind.Location,
        GraphicKind.Headline => IconKind.Headline,
        GraphicKind.Ticker => IconKind.Ticker,
        GraphicKind.Quote => IconKind.Quote,
        GraphicKind.KeyFigure => IconKind.Figure,
        GraphicKind.BulletList => IconKind.BulletList,
        GraphicKind.SourceCredit => IconKind.SourceCredit,
        GraphicKind.Tag => IconKind.Tag,
        GraphicKind.Title => IconKind.Title,
        GraphicKind.Credits => IconKind.Credits,
        GraphicKind.Design => IconKind.Palette,
        _ => IconKind.Logo
    };

    /// <summary>Labels of the text fields; null for those the graphic doesn't use.</summary>
    public static (string? Title, string? Subtitle, string? Kicker) FieldsOf(GraphicKind kind) => kind switch
    {
        GraphicKind.LowerThird => ("Name", "Role", null),
        GraphicKind.Location => ("Place", "Date or time", null),
        GraphicKind.Headline => ("Headline", "Second line", "Kicker"),
        GraphicKind.Ticker => ("News items, one per line", null, "Label"),
        GraphicKind.Quote => ("Quotation", "Role", "Who said it"),
        GraphicKind.KeyFigure => ("Figure", "What it means", "Source"),
        GraphicKind.BulletList => ("Points, one per line", null, "Heading"),
        GraphicKind.SourceCredit => ("Owner of the pictures", null, "Before it"),
        GraphicKind.Tag => ("Text", "Detail", null),
        GraphicKind.Title => ("Title", "Subtitle", "Kicker"),
        GraphicKind.Credits => ("One per line: “Camera: Ana Ruiz”", null, null),
        _ => (null, null, null)
    };
}
