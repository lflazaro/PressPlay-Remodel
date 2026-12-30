using System.Windows.Media;

namespace PressPlay.Models;

/// <summary>A design to start from.</summary>
public sealed record TitleTemplate(string Name, TitleDesign Design);

/// <summary>Starting points for what the ready-made graphics don't do, with the colours and the fonts of the station.</summary>
public static class TitleTemplates
{
    /// <summary>What the texts say until somebody writes in them. If one gets to the story, the check before publishing says so.</summary>
    internal static readonly string[] Examples =
    {
        "What is being compared", "What led to this", "What happened then", "What happened later", "What happened now", "The lines before it, to give the context", "and how it goes on afterwards",
        "Name of the document", "@username", "Date of the post", "Their reasons, in a sentence", "What this part is about", "Source of the figures"
    };

    /// <summary>The size of a new design: 1080 on its short side, whatever the project has.</summary>
    public static (double Width, double Height) SizeFor(double aspect) => aspect >= 1 ? (Math.Round(1080 * aspect), 1080) : (1080, Math.Round(1080 / aspect));

    private static readonly Color Ink = Color.FromRgb(0x17, 0x1A, 0x20), Grey = Color.FromRgb(0x7A, 0x80, 0x8A);

    private static Color Faded(Color color, double opacity) => Color.FromArgb((byte)Math.Round(255 * opacity), color.R, color.G, color.B);

    /// <summary>A little lighter or darker, for backgrounds that aren't flat.</summary>
    private static Color Mix(Color a, Color b, double share)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    private sealed class Sheet(BrandKit brand, double width, double height)
    {
        public double W { get; } = width;
        public double H { get; } = height;
        public bool IsTall { get; } = height > width;
        public double M => W * 0.075;
        public Color Back => brand.PrimaryColor;
        public Color Accent => brand.AccentColor;
        public Color Words => brand.TextColor;
        private readonly TitleDesign _design = new() { Width = width, Height = height };

        private TitleLayer Add(TitleLayer layer)
        {
            _design.Layers.Add(layer);
            return layer;
        }

        public TitleLayer Text(string name, string text, double x, double y, double width, double size, Color color, bool isHeading = false, bool isBold = false, TextSide side = TextSide.Left) => Add(new TitleLayer
        {
            Kind = TitleLayerKind.Text, Name = name, Text = text, X = x, Y = y, Width = width, Size = size, Fill = color, Font = isHeading ? brand.HeadingFont : brand.BodyFont, IsBold = isHeading || isBold, Side = side,
            LineHeight = isHeading ? 1.1 : 1.25
        });

        public TitleLayer Box(string name, double x, double y, double width, double height, Color color, Color? end = null, double angle = 90) =>
            Add(new TitleLayer { Kind = TitleLayerKind.Rectangle, Name = name, X = x, Y = y, Width = width, Height = height, Fill = color, FillEnd = end, FillAngle = angle });

        public TitleLayer Dot(double x, double y, double size, Color color) => Add(new TitleLayer { Kind = TitleLayerKind.Ellipse, Name = "Dot", X = x, Y = y, Width = size, Height = size, Fill = color });

        public TitleLayer Picture(string name, double x, double y, double width, double height, double corner = 0) =>
            Add(new TitleLayer { Kind = TitleLayerKind.Image, Name = name, X = x, Y = y, Width = width, Height = height, Corner = corner });

        public void Background() => Box("Background", 0, 0, W, H, Mix(Back, Colors.White, 0.07), Mix(Back, Colors.Black, 0.22), 60);

        public void Heading(string text)
        {
            Box("Line", M, H * 0.1, 110, 8, Accent);
            Text("Heading", text, M, H * 0.1 + 26, W - 2 * M, 58, Words, isHeading: true);
        }

        public static void Shadow(TitleLayer layer) => (layer.Shadow, layer.ShadowX, layer.ShadowY, layer.ShadowBlur) = (Color.FromArgb(0x90, 0, 0, 0), 0, 14, 44);

        public TitleTemplate As(string name) => new(name, _design);
    }

    public static IReadOnlyList<TitleTemplate> For(BrandKit brand, double aspect)
    {
        var (width, height) = SizeFor(aspect);
        Sheet New() => new(brand, width, height);
        return new[] { New().As("Blank"), Opening(New()), Section(New()), TwoFigures(New()), ThreeDates(New()), ForAndAgainst(New()), Document(New()), Post(New()), OnThePhone(New()), Shoulder(New()) };
    }

    private static TitleTemplate Opening(Sheet s)
    {
        s.Box("Shade", 0, s.H * 0.4, s.W, s.H * 0.6, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xD8, 0, 0, 0));
        double y = s.H * (s.IsTall ? 0.62 : 0.6);
        s.Box("Line", s.M, y, 130, 9, s.Accent);
        s.Text("Kicker", "REPORT", s.M, y + 34, s.W - 2 * s.M, 38, Colors.White, isBold: true).Spacing = 5;
        s.Text("Title", "The headline goes here", s.M, y + 90, s.W * (s.IsTall ? 0.86 : 0.72), s.IsTall ? 104 : 118, Colors.White, isHeading: true);
        return s.As("Opening title");
    }

    private static TitleTemplate Section(Sheet s)
    {
        s.Background();
        s.Box("Edge", 0, 0, 26, s.H, s.Accent);
        s.Text("Number", "1", s.M, s.H * 0.24, 400, 260, s.Accent, isHeading: true);
        s.Text("Title", "What this part is about", s.M, s.H * 0.24 + 300, s.W * (s.IsTall ? 0.84 : 0.7), 116, s.Words, isHeading: true);
        return s.As("Section");
    }

    private static TitleTemplate TwoFigures(Sheet s)
    {
        s.Background();
        s.Heading("What is being compared");
        double column = s.IsTall ? s.W - 2 * s.M : s.W / 2 - s.M - 50;
        void Figure(string name, string figure, double x, double y, Color color)
        {
            s.Text(name, figure, x, y, column, 220, color, isHeading: true);
            s.Text($"{name}, meaning", "what the figure means", x, y + 250, column, 48, Faded(s.Words, 0.86));
        }
        Figure("First figure", "42 %", s.M, s.H * (s.IsTall ? 0.24 : 0.34), s.Words);
        if (s.IsTall) s.Box("Division", s.M, s.H * 0.505, column, 3, Faded(s.Words, 0.3));
        else s.Box("Division", s.W / 2 - 1.5, s.H * 0.36, 3, s.H * 0.36, Faded(s.Words, 0.3));
        Figure("Second figure", "17 %", s.IsTall ? s.M : s.W / 2 + 50, s.H * (s.IsTall ? 0.55 : 0.34), s.Accent);
        s.Text("Source", "Source of the figures", s.M, s.H * 0.88, s.W - 2 * s.M, 32, Faded(s.Words, 0.6));
        return s.As("Two figures");
    }

    private static TitleTemplate ThreeDates(Sheet s)
    {
        s.Background();
        s.Heading("What led to this");
        var steps = new[] { ("March 2019", "What happened then"), ("June 2023", "What happened later"), ("Today", "What happened now") };
        if (s.IsTall)
        {
            double top = s.H * 0.28, row = s.H * 0.19;
            s.Box("Line of time", s.M + 11, top + 26, 4, row * 2, Faded(s.Words, 0.35));
            for (int i = 0; i < 3; i++)
            {
                s.Dot(s.M, top + 14 + i * row, 26, i == 2 ? s.Accent : s.Words);
                s.Text($"Date {i + 1}", steps[i].Item1, s.M + 70, top - 6 + i * row, s.W - 2 * s.M - 70, 54, i == 2 ? s.Accent : s.Words, isHeading: true);
                s.Text($"Event {i + 1}", steps[i].Item2, s.M + 70, top + 66 + i * row, s.W - 2 * s.M - 70, 46, Faded(s.Words, 0.86));
            }
        }
        else
        {
            double line = s.H * 0.5, step = (s.W - 2 * s.M) / 3;
            s.Box("Line of time", s.M, line - 2, s.W - 2 * s.M, 4, Faded(s.Words, 0.35));
            for (int i = 0; i < 3; i++)
            {
                s.Dot(s.M + i * step, line - 13, 26, i == 2 ? s.Accent : s.Words);
                s.Text($"Date {i + 1}", steps[i].Item1, s.M + i * step, line - 100, step - 50, 58, i == 2 ? s.Accent : s.Words, isHeading: true);
                s.Text($"Event {i + 1}", steps[i].Item2, s.M + i * step, line + 42, step - 60, 44, Faded(s.Words, 0.86));
            }
        }
        return s.As("Three dates");
    }

    private static TitleTemplate ForAndAgainst(Sheet s)
    {
        s.Background();
        s.Heading("What is being compared");
        double gap = 44, column = s.IsTall ? s.W - 2 * s.M : (s.W - 2 * s.M - gap) / 2, tall = s.H * (s.IsTall ? 0.29 : 0.5);
        for (int i = 0; i < 2; i++)
        {
            double x = s.IsTall ? s.M : s.M + i * (column + gap), y = s.H * (s.IsTall ? 0.24 : 0.31) + (s.IsTall ? i * (tall + gap) : 0);
            s.Box(i == 0 ? "Panel, in favour" : "Panel, against", x, y, column, tall, Faded(s.Words, 0.08));
            s.Box(i == 0 ? "Band, in favour" : "Band, against", x, y, column, 92, i == 0 ? Color.FromRgb(0x1E, 0x8E, 0x63) : Color.FromRgb(0xC2, 0x3B, 0x35));
            s.Text(i == 0 ? "In favour" : "Against", i == 0 ? "In favour" : "Against", x + 32, y + 18, column - 64, 48, Colors.White, isHeading: true);
            s.Text(i == 0 ? "Reasons in favour" : "Reasons against", "Their reasons, in a sentence", x + 32, y + 128, column - 64, 50, s.Words);
        }
        return s.As("For and against");
    }

    private static TitleTemplate Document(Sheet s)
    {
        s.Box("Shade", 0, 0, s.W, s.H, Color.FromArgb(0x84, 0, 0, 0));
        double x = s.W * (s.IsTall ? 0.07 : 0.17), y = s.H * (s.IsTall ? 0.22 : 0.12), w = s.W - 2 * x, h = s.H - 2 * y, inside = w - 150;
        Sheet.Shadow(s.Box("Paper", x, y, w, h, Color.FromRgb(0xFB, 0xFA, 0xF6)));
        void Serif(TitleLayer text, bool isBold = false) => (text.Font, text.IsBold) = ("Georgia", isBold);
        s.Text("Document", "Name of the document", x + 75, y + 62, inside, 34, Grey, isBold: true);
        s.Box("Rule", x + 75, y + 122, inside, 3, Color.FromRgb(0xD8, 0xD5, 0xCB));
        Serif(s.Text("Before", "The lines before it, to give the context…", x + 75, y + 168, inside, 42, Grey));
        s.Box("Highlighter", x + 55, y + 262, inside + 40, s.IsTall ? 330 : 178, Color.FromRgb(0xFF, 0xE6, 0x5C));
        Serif(s.Text("Highlighted", "The words that matter, exactly as they were said", x + 75, y + 276, inside, 60, Ink), true);
        Serif(s.Text("After", "…and how it goes on afterwards.", x + 75, y + (s.IsTall ? 640 : 484), inside, 42, Grey));
        s.Text("Page", "Page 12", x + 75, y + h - 92, inside, 32, Grey, side: TextSide.Right);
        return s.As("From a document");
    }

    private static TitleTemplate Post(Sheet s)
    {
        s.Box("Shade", 0, 0, s.W, s.H, Color.FromArgb(0x84, 0, 0, 0));
        double x = s.W * (s.IsTall ? 0.07 : 0.21), w = s.W - 2 * x, h = s.IsTall ? 820 : 620, y = (s.H - h) / 2, inside = w - 140;
        var card = s.Box("Card", x, y, w, h, Colors.White);
        card.Corner = 34;
        Sheet.Shadow(card);
        s.Picture("Profile picture", x + 70, y + 64, 116, 116, 58);
        s.Text("Name", "Name Surname", x + 214, y + 66, inside - 144, 46, Ink, isBold: true);
        s.Text("User", "@username", x + 214, y + 126, inside - 144, 36, Grey);
        s.Text("Post", "The words that matter, exactly as they were said", x + 70, y + 226, inside, 58, Ink);
        s.Text("Date", "Date of the post", x + 70, y + h - 94, inside, 34, Grey);
        return s.As("Post on a network");
    }

    private static TitleTemplate OnThePhone(Sheet s)
    {
        s.Background();
        double size = s.IsTall ? 560 : 480, x = s.IsTall ? (s.W - size) / 2 : s.W * 0.14, y = s.IsTall ? s.H * 0.2 : (s.H - size) / 2;
        var picture = s.Picture("Portrait", x, y, size, size, size / 2);
        (picture.Outline, picture.OutlineWidth) = (s.Accent, 10);
        double left = s.IsTall ? s.M : x + size + 90, top = s.IsTall ? y + size + 90 : s.H * 0.5 - 150, width = s.W - left - s.M;
        var side = s.IsTall ? TextSide.Center : TextSide.Left;
        s.Text("Kicker", "ON THE PHONE", left, top, width, 38, s.Accent, isBold: true, side: side).Spacing = 5;
        s.Text("Name", "Name Surname", left, top + 64, width, 104, s.Words, isHeading: true, side: side);
        s.Text("Role", "Role or organisation", left, top + (s.IsTall ? 320 : 194), width, 50, Faded(s.Words, 0.8), side: side);
        return s.As("On the phone");
    }

    private static TitleTemplate Shoulder(Sheet s)
    {
        double w = s.W * (s.IsTall ? 0.72 : 0.33), h = w * 9 / 16, x = s.IsTall ? (s.W - w) / 2 : s.W * 0.61, y = s.H * (s.IsTall ? 0.1 : 0.17);
        var picture = s.Picture("Picture", x, y, w, h);
        Sheet.Shadow(picture);
        s.Box("Strap", x, y + h, w, 124, s.Back);
        s.Box("Edge", x, y + h, 12, 124, s.Accent);
        s.Text("Headline", "The headline goes here", x + 40, y + h + 34, w - 70, 48, s.Words, isHeading: true);
        return s.As("Beside the presenter");
    }
}
