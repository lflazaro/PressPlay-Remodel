using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PressPlay.Commands;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Serialization;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Views.Panels;

/// <summary>Names, headlines, figures and credits, all with the look of the station.</summary>
public sealed class GraphicsPanel : PanelBase
{
    private static readonly GraphicKind[] Kinds =
    {
        GraphicKind.LowerThird, GraphicKind.Location, GraphicKind.Headline, GraphicKind.Quote, GraphicKind.KeyFigure, GraphicKind.BulletList,
        GraphicKind.Tag, GraphicKind.SourceCredit, GraphicKind.Title, GraphicKind.Ticker, GraphicKind.Credits, GraphicKind.Logo
    };

    /// <summary>Quick ways of not starting from the colours of the house.</summary>
    private static readonly (string Name, string Primary, string Accent, string Text)[] Schemes =
    {
        ("Night and red", "#161A22", "#E53A2B", "#FFFFFF"), ("Navy and yellow", "#10284B", "#FFC629", "#FFFFFF"), ("White and blue", "#F4F6F9", "#1565D8", "#14181F"),
        ("Green", "#0E3B34", "#5BD6A0", "#FFFFFF"), ("Ivory and wine", "#F5EFE3", "#8C1C2F", "#231A17"), ("Violet", "#241539", "#B07CFF", "#FFFFFF")
    };

    private readonly Action<GraphicTrackItem> _add;
    private readonly TileGrid _tiles = new() { Margin = new Thickness(9, 9, 9, 12) };
    private readonly Dictionary<GraphicKind, Tile> _tileOf = new();
    private readonly StackPanel _own = new() { Margin = new Thickness(9, 0, 9, 12) };
    private readonly StackPanel _suggestions = new() { Margin = new Thickness(9, 9, 9, 0) };
    private readonly GraphicsRenderer _renderer;
    private string _drawn = "", _suggested = "?";
    private int _round;

    public GraphicsPanel(EditorSession session, CommandSet commands, Action<GraphicTrackItem> add) : base(session, commands, "Graphics")
    {
        _add = add;
        _renderer = new GraphicsRenderer(session.Frames);
        Actions.Children.Add(Command("title-editor", "Title editor", "Quiet"));
        foreach (var kind in Kinds)
        {
            var name = GraphicNames.NameOf(kind);
            var tile = new Tile(name, "Click or drag to add") { Drag = () => new GraphicDrag(name, () => Create(kind)) };
            tile.Clicked += () => _add(Create(kind));
            _tileOf[kind] = tile;
            _tiles.Children.Add(tile);
        }
        TitleLibrary.Changed += ShowOwn;
        Scroll.Content = Ui.Column(0, _suggestions, _tiles, _own, BrandSection());
        session.Opened += () => _drawn = "";
    }

    private GraphicTrackItem Create(GraphicKind kind) => GraphicFactory.Create(kind, Project, Session.Settings, PersonNow(kind));

    /// <summary>The file on screen at the playhead, to fill the graphic with its data.</summary>
    private ProjectClip? PersonNow(GraphicKind kind)
    {
        int at = Session.Programme.Position;
        var clips = Project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false }).Select(t => Project.ClipOf(t.ItemAt(at))).OfType<ProjectClip>();
        return kind switch
        {
            GraphicKind.LowerThird or GraphicKind.Quote => clips.FirstOrDefault(c => c.Speaker.Length > 0),
            GraphicKind.SourceCredit => clips.FirstOrDefault(c => c.CreditText.Length > 0),
            GraphicKind.Location => clips.FirstOrDefault(c => c.Location.Length > 0) ?? clips.FirstOrDefault(),
            _ => null
        };
    }

    protected override void Update()
    {
        Rows.Refresh();
        Suggest();
        Draw();
    }

    // ── What is missing ─────────────────────────────────────────────────────

    private void Suggest()
    {
        var names = AutoGraphics.MissingNames(Project);
        var credits = AutoGraphics.MissingCredits(Project);
        var key = string.Join("|", names.Select(n => $"{n.Frame}{n.Clip.Speaker}")) + "#" + string.Join("|", credits.Select(c => $"{c.From}{c.Credit}"));
        if (key == _suggested)
            return;
        _suggested = key;
        _suggestions.Children.Clear();
        if (names.Count + credits.Count == 0)
            return;
        var lines = new List<UIElement?>();
        foreach (var (frame, clip) in names.Take(4))
            lines.Add(Line(IconKind.LowerThird, clip.Speaker, clip.SpeakerRole.Length > 0 ? clip.SpeakerRole : $"at {Time(frame)}", "Add", () => AddName(frame, clip)));
        if (names.Count > 4)
            lines.Add(Remark($"And {names.Count - 4} more."));
        if (credits.Count > 0)
            lines.Add(Line(IconKind.SourceCredit, credits.Count == 1 ? credits[0].Credit : $"{credits.Count} picture credits", "required by their licence", "Add", () => Commands.Run("credits-auto")));
        _suggestions.Children.Add(Ui.Card(Ui.Column(8, Ui.Text("Missing on screen", "Label"), Ui.Column(6, lines.ToArray())), new Thickness(12, 9, 10, 10)));
    }

    private static UIElement Line(IconKind icon, string title, string detail, string action, Action run)
    {
        var button = Ui.Button(action, run);
        button.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Columns("Auto,*,Auto", Ui.Icon(icon, 18, Palette.Graphics, new Thickness(0, 0, 10, 0)), Ui.Column(0, Ui.Text(title), Ui.Text(detail, "Small")).Margin(0, 0, 8, 0), button);
    }

    private void AddName(int frame, ProjectClip clip)
    {
        var name = GraphicFactory.Create(GraphicKind.LowerThird, Project, Session.Settings, clip);
        // One second after the person appears: first the face, then the name.
        int from = frame + FrameRates.ToFrames(1, Fps);
        Session.Editor.Overwrite(Session.Editor.FreeTrack(TimelineTrackType.Video, TrackRole.Graphics, from, from + name.Length), from, name);
        Session.CommitEdit("Name on screen");
        GoTo(from + FrameRates.ToFrames(0.8, Fps));
        Session.Select(name);
    }

    // ── Designs kept from the title editor ──────────────────────────────────

    private void ShowOwn()
    {
        _own.Children.Clear();
        var designs = TitleLibrary.Load();
        if (designs.Count == 0)
            return;
        var tiles = new TileGrid { Columns = _tiles.Columns, Aspect = Project.AspectRatio };
        foreach (var template in designs)
        {
            GraphicTrackItem Make() => new() { Kind = GraphicKind.Design, Design = template.Design, Animation = GraphicAnimation.Fade, Length = Math.Max(1, FrameRates.ToFrames(Session.Settings.GraphicSeconds, Fps)) };
            var tile = new Tile(template.Name, "Click or drag to add") { Drag = () => new GraphicDrag(template.Name, Make), Picture = TitleEditor.PictureOf(template.Design, Session.Frames, Project.AspectRatio, 384) };
            tile.Clicked += () => _add(Make());
            tiles.Children.Add(tile);
        }
        _own.Children.Add(Ui.Text("Your designs", "Label", margin: new Thickness(0, 0, 0, 6)));
        _own.Children.Add(tiles);
    }

    // ── Pictures of the templates ───────────────────────────────────────────

    private async void Draw()
    {
        bool isVertical = Project.AspectRatio < 0.8;
        int width = isVertical ? 432 : 768, height = (int)Math.Round(width / Project.AspectRatio);
        var items = Kinds.Select(k => GraphicFactory.Create(k, Project, Session.Settings)).ToList();
        foreach (var item in items) item.Length = FrameRates.ToFrames(6, Fps);
        var brand = Project.Brand.Clone();
        var key = $"{width}x{height}@{Fps}" + string.Join("|", items.Select(i => i.Title + i.Subtitle + i.Kicker)) + brand.StationName + brand.PrimaryColor + brand.AccentColor + brand.TextColor + brand.HeadingFont + brand.BodyFont + brand.LogoPath + brand.Style;
        if (key == _drawn)
            return;
        _drawn = key;
        (_tiles.Columns, _tiles.Aspect) = (isVertical ? 3 : 2, Project.AspectRatio);
        _tiles.InvalidateMeasure();
        ShowOwn();
        int round = ++_round;
        double fps = Fps;
        try
        {
            foreach (var item in items)
            {
                var picture = await Task.Run(() => Preview(item, brand, width, height, fps));
                if (round != _round)
                    return;
                _tileOf[item.Kind].Picture = picture;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Pictures of the graphics", ex);
        }
    }

    private BitmapSource Preview(GraphicTrackItem item, BrandKit brand, int width, int height, double fps)
    {
        BitmapSource? over = null;
        Int32Rect place = default;
        lock (_renderer)
        {
            using var graphic = _renderer.Render(item, brand, width, height, FrameRates.ToFrames(2.2, fps), fps);
            if (graphic is not null)
            {
                over = BitmapSource.Create(graphic.Buffer.Width, graphic.Buffer.Height, 96, 96, PixelFormats.Pbgra32, null, graphic.Buffer.Pointer, (int)graphic.Buffer.ByteCount, graphic.Buffer.Stride);
                place = new Int32Rect(graphic.X, graphic.Y, graphic.Buffer.Width, graphic.Buffer.Height);
            }
        }
        var visual = new DrawingVisual();
        using (var c = visual.RenderOpen())
        {
            // Something like a picture behind, neither black nor white.
            c.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x7B, 0x8A, 0x99), Color.FromRgb(0x3C, 0x46, 0x52), 90), null, new Rect(0, 0, width, height));
            c.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), null, new Point(width * 0.5, height * 0.42), Math.Min(width, height) * 0.17, Math.Min(width, height) * 0.2);
            c.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), null, new Point(width * 0.5, height * 1.05), Math.Min(width, height) * 0.4, Math.Min(width, height) * 0.42);
            if (over is not null)
                c.DrawImage(over, new Rect(place.X, place.Y, place.Width, place.Height));
            else
                c.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 1.5) { DashStyle = DashStyles.Dash }, new RectangleGeometry(new Rect(width * 0.8, height * 0.07, width * 0.14, height * 0.13), 4, 4));
        }
        // Closer than the whole frame, where the words would be too small to judge them.
        double share = over is null ? 1 : Math.Clamp(Math.Max(place.Width * 1.16 / width, place.Height * 1.3 / height), 0.52, 1), w = width * share, h = height * share;
        double x = Math.Clamp(place.X + place.Width / 2.0 - w / 2, 0, width - w), y = Math.Clamp(place.Y + place.Height / 2.0 - h / 2, 0, height - h);
        visual.Transform = new MatrixTransform(0.5 / share, 0, 0, 0.5 / share, -x * 0.5 / share, -y * 0.5 / share);
        var target = new RenderTargetBitmap(width / 2, height / 2, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    // ── Look of the station ─────────────────────────────────────────────────

    private UIElement BrandSection()
    {
        BrandKit Brand() => Project.Brand;
        var fonts = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var schemes = new WrapPanel();
        foreach (var (name, primary, accent, text) in Schemes)
        {
            var sample = new Border { Width = 34, Height = 18, Background = Palette.Make(primary), BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), Child = new Grid { Children = { new Border { Width = 9, HorizontalAlignment = HorizontalAlignment.Left, Background = Palette.Make(accent) }, new Border { Background = Bevel.Shine } } } };
            var button = new Button { Style = Ui.Style("Tool"), Content = sample, Width = 44, Height = 28, ToolTip = name, Margin = new Thickness(0, 0, 3, 0) };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) =>
            {
                (Brand().PrimaryColor, Brand().AccentColor, Brand().TextColor) = (Palette.Make(primary).Color, Palette.Make(accent).Color, Palette.Make(text).Color);
                Session.Commit("Colours of the station");
            };
            schemes.Children.Add(button);
        }
        var logo = Remark("");
        logo.TextTrimming = TextTrimming.CharacterEllipsis;
        logo.TextWrapping = TextWrapping.NoWrap;
        logo.VerticalAlignment = VerticalAlignment.Center;
        Rows.Follow(() =>
        {
            logo.Text = Brand().LogoPath.Length > 0 ? Path.GetFileName(Brand().LogoPath) : "None";
            logo.ToolTip = Brand().LogoPath;
        });
        UIElement Colour(string name, Func<Color> get, Action<Color> set) => Rows.Colour(name, () => get(), v => { if (v is { } c) set(c); }, get, "", null);
        return Section("Station look", false,
            Rows.Labelled("Name", Rows.Text(() => Brand().StationName, v => Brand().StationName = v, "Name of the station", "Station name")),
            schemes,
            Colour("Background", () => Brand().PrimaryColor, v => Brand().PrimaryColor = v),
            Colour("Accent", () => Brand().AccentColor, v => Brand().AccentColor = v),
            Colour("Text", () => Brand().TextColor, v => Brand().TextColor = v),
            Rows.Choice("Design", Enum.GetValues<GraphicStyle>(), Inspector.NameOf, () => Brand().Style, v => Brand().Style = v, "Design of the graphics", "New graphics only"),
            Rows.Choice("Headings", fonts, f => f, () => Brand().HeadingFont, v => Brand().HeadingFont = v, "Font of the headings"),
            Rows.Choice("Text font", fonts, f => f, () => Brand().BodyFont, v => Brand().BodyFont = v, "Font of the text"),
            Rows.Labelled("Logo", Ui.Columns("*,Auto,Auto", logo, Ui.Button("Browse…", ChooseLogo, tip: "Best as a transparent PNG"), Ui.Button(null, () =>
            {
                Brand().LogoPath = "";
                Session.Commit("Logo");
            }, IconKind.Close, "SmallTool", "No logo"))),
            Ui.Row(Ui.Button("Save as default", () =>
            {
                Session.Settings.Brand = Brand().Clone();
                Session.Settings.Save();
                Session.Notify("New projects will use this look.", NoticeKind.Good);
            }, IconKind.Done)).Margin(0, 4, 0, 0));
    }

    private void ChooseLogo()
    {
        var dialog = new OpenFileDialog { Filter = "Pictures|*.png;*.svg;*.jpg;*.jpeg;*.webp;*.bmp|All files|*.*", Title = "Logo of the station" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        Project.Brand.LogoPath = dialog.FileName;
        Session.Commit("Logo");
    }
}
