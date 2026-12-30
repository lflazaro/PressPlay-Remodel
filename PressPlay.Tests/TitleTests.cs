using System.IO;
using System.Windows.Media;
using PressPlay.Editing;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Serialization;

namespace PressPlay.Tests;

public class TitleTests
{
    private static TitleLayer Box(double x, double y, double width, double height, Color? fill = null, string name = "") =>
        new() { Kind = TitleLayerKind.Rectangle, X = x, Y = y, Width = width, Height = height, Fill = fill ?? Colors.Red, Name = name };

    private static TitleDesign Design(params TitleLayer[] layers) => new() { Width = 400, Height = 200, Layers = layers.ToList() };

    private static unsafe Color At(PixelBuffer picture, int x, int y)
    {
        byte* p = picture.Row(y) + x * 4;
        return Color.FromArgb(p[3], p[2], p[1], p[0]);
    }

    private static PixelBuffer Draw(TitleDesign design)
    {
        using var images = new FrameSource(16L << 20);
        return TitleLibrary.Draw(design, images, 400, 200);
    }

    // ── Designs ─────────────────────────────────────────────────────────────

    [Fact]
    public void Two_designs_are_the_same_if_they_look_the_same()
    {
        var one = Design(Box(0, 0, 10, 10));
        Assert.Equal(one, one.Copy());
        Assert.Equal(one, TitleDesign.Parse(one.ToJson()));
        var other = one.With(d => d.Layers[0].X = 5);
        Assert.NotEqual(one, other);
        Assert.Equal(0, one.Layers[0].X);
    }

    [Fact]
    public void Its_words_go_from_top_to_bottom_and_it_knows_if_it_covers_everything()
    {
        var design = Design(new TitleLayer { Text = " Second ", Y = 100 }, new TitleLayer { Text = "First", Y = 20 }, new TitleLayer { Text = "Hidden", IsHidden = true }, Box(0, 0, 400, 200));
        Assert.Equal("First\nSecond", design.Words);
        Assert.True(design.IsOpaque);
        Assert.False(design.With(d => d.Layers[3].Opacity = 0.9).IsOpaque);
        Assert.False(design.With(d => d.Layers[3].Width = 300).IsOpaque);
        Assert.False(design.With(d => d.Layers[3].FillEnd = Color.FromArgb(100, 0, 0, 0)).IsOpaque);
    }

    [Fact]
    public void Templates_fit_in_every_shape_of_frame()
    {
        foreach (double aspect in new[] { 16.0 / 9, 1, 9.0 / 16 })
        {
            var all = TitleTemplates.For(new BrandKit(), aspect);
            Assert.Equal(all.Count, all.Select(t => t.Name).Distinct().Count());
            foreach (var (name, design) in all.Select(t => (t.Name, t.Design)))
            {
                Assert.Equal(aspect, design.Width / design.Height, 2);
                foreach (var layer in design.Layers)
                {
                    if (layer.Kind == TitleLayerKind.Text) layer.Height = TitlePainter.HeightOf(layer);
                    var box = TitleDesk.BoundsOf(layer);
                    Assert.True(box.Left >= -1 && box.Top >= -1 && box.Right <= design.Width + 1 && box.Bottom <= design.Height + 1, $"{name}, {aspect:0.00}: {layer.Label}");
                }
                // The check before airing has to notice when nobody has written on it.
                if (design.Words.Length == 0)
                    continue;
                var project = Project.CreateDefault();
                project.Tracks[0].Items.Add(new GraphicTrackItem { Kind = GraphicKind.Design, Design = design, Length = 500 });
                Assert.True(Preflight.Check(new TimelineEditor(project), new Common.AppSettings(), DateTime.Now).Any(f => f.Title.EndsWith("placeholder text")), name);
            }
        }
    }

    // ── Painting ────────────────────────────────────────────────────────────

    [Fact]
    public void Shapes_have_their_colour_their_place_and_their_transparency()
    {
        using var picture = Draw(Design(Box(0, 0, 100, 200), Box(100, 0, 100, 200, Colors.Blue) , new TitleLayer { Kind = TitleLayerKind.Ellipse, X = 200, Width = 100, Height = 100, Fill = Colors.Lime }, Box(300, 0, 100, 200, Colors.White)));
        Assert.Equal((Colors.Red, Colors.Blue, Colors.Lime), (At(picture, 50, 100), At(picture, 150, 100), At(picture, 250, 50)));
        Assert.Equal(0, At(picture, 202, 2).A);
        using var faded = Draw(Design(Box(0, 0, 400, 200).Copy() is var b ? Faded(b) : b));
        Assert.InRange(At(faded, 200, 100).A, 127, 129);

        static TitleLayer Faded(TitleLayer layer)
        {
            layer.Opacity = 0.5;
            return layer;
        }
    }

    [Fact]
    public void Gradients_go_in_their_direction_and_turned_pieces_turn_around_their_centre()
    {
        var down = Box(0, 0, 400, 200, Colors.Black);
        (down.FillEnd, down.FillAngle) = (Colors.White, 90);
        using var gradient = Draw(Design(down));
        Assert.True(At(gradient, 200, 5).R < 20 && At(gradient, 200, 195).R > 235);
        Assert.Equal(At(gradient, 10, 100), At(gradient, 390, 100));

        var turned = Box(100, 80, 200, 40);
        turned.Rotation = 90;
        using var picture = Draw(Design(turned));
        Assert.Equal((255, 0), (At(picture, 200, 20).A, At(picture, 120, 100).A));
    }

    [Fact]
    public void Texts_are_written_in_their_box_and_grow_downwards()
    {
        var text = new TitleLayer { Text = "News", X = 20, Y = 20, Width = 360, Size = 40, Side = TextSide.Right };
        double one = TitlePainter.HeightOf(text);
        using var picture = Draw(Design(text));
        Assert.True(Ink(picture, 200, 380) > 100);
        Assert.Equal(0, Ink(picture, 20, 200));
        Assert.Equal(one * 2, TitlePainter.HeightOf(text.With("Two\nlines")), 3);
        text.Width = 120;
        Assert.True(TitlePainter.HeightOf(text.With("Several words that don't fit")) > one * 2);
        Assert.True(TitlePainter.WidthOf(text) > TitlePainter.WidthOf(text.With("N")));

        static int Ink(PixelBuffer picture, int from, int to)
        {
            int count = 0;
            for (int y = 0; y < 200; y++)
                for (int x = from; x < to; x++)
                    if (At(picture, x, y).A > 128) count++;
            return count;
        }
    }

    [Fact]
    public void Drawings_in_SVG_are_painted_and_broken_ones_do_no_harm()
    {
        using var folder = new TemporaryFolder();
        var good = folder["logo ñ.svg"];
        File.WriteAllText(good, "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 40 20'><rect width='20' height='20' fill='#ff0000'/><rect x='20' width='20' height='20' fill='#0000ff'/></svg>");
        Assert.Equal((2400, 1200), VectorImages.SizeOf(good));
        using var picture = Draw(Design(new TitleLayer { Kind = TitleLayerKind.Image, Width = 400, Height = 200, ImagePath = good }));
        Assert.Equal((Colors.Red, Colors.Blue), (At(picture, 100, 100), At(picture, 300, 100)));

        File.WriteAllText(folder["broken.svg"], "<svg><rect");
        Assert.Throws<NotSupportedException>(() => VectorImages.Load(folder["broken.svg"]));
        using var gap = Draw(Design(new TitleLayer { Kind = TitleLayerKind.Image, Width = 400, Height = 200, ImagePath = folder["gone.png"] }));
        Assert.True(At(gap, 100, 20).A > 0);
    }

    // ── The desk ────────────────────────────────────────────────────────────

    [Fact]
    public void Everything_on_the_desk_can_be_undone() => Sta.Run(() =>
    {
        var original = Design(Box(0, 0, 50, 50, name: "a"));
        var desk = new TitleDesk(original);
        Assert.False(desk.IsChanged || desk.CanUndo);
        desk.Add(Box(100, 0, 50, 50, name: "b"));
        desk.MoveBy(10, 5);
        Assert.True(desk.Commit("Move"));
        Assert.False(desk.Commit("Move"));
        desk.Primary!.Name = "b2";
        desk.CommitSoon("Name");
        desk.Primary.Name = "b3";
        desk.CommitSoon("Name");
        desk.Undo();
        Assert.Equal(("b", 110, 5), (desk.Primary!.Name, desk.Primary.X, desk.Primary.Y));
        desk.Undo();
        Assert.Equal(100, desk.Design.Layers[1].X);
        desk.Undo();
        Assert.False(desk.IsChanged);
        Assert.Equal(original, desk.Design);
        for (int i = 0; i < 3; i++) desk.Redo();
        Assert.Equal("b3", desk.Design.Layers[1].Name);
        Assert.False(desk.CanRedo);
        Assert.Single(original.Layers);
    });

    [Fact]
    public void Lining_up_spreading_and_ordering() => Sta.Run(() =>
    {
        var desk = new TitleDesk(Design(Box(10, 10, 20, 20, name: "a"), Box(100, 50, 40, 20, name: "b"), Box(300, 90, 60, 20, name: "c")));
        TitleLayer L(string name) => desk.Design.Layers.Single(l => l.Name == name);
        desk.SelectAll();
        desk.Align(null, 0);
        Assert.Equal(new double[] { 10, 10, 10 }, desk.Design.Layers.Select(l => l.Y));
        desk.Distribute(isVertical: false);
        // From 10 to 360 with 120 of boxes: two gaps of 115.
        Assert.Equal(new double[] { 10, 145, 300 }, desk.Design.Layers.Select(l => l.X));

        // Alone, it lines up with the frame and its 5 % margin.
        desk.Select(L("b"));
        desk.Align(1, 0.5);
        Assert.Equal((340, 90), (L("b").X, L("b").Y));

        desk.Select(L("a"));
        desk.Raise(1);
        Assert.Equal("bac", string.Concat(desk.Design.Layers.Select(l => l.Name)));
        desk.Select(L("b"), adds: true);
        desk.Raise(1);
        Assert.Equal("cba", string.Concat(desk.Design.Layers.Select(l => l.Name)));
        desk.Raise(1);
        Assert.Equal("cba", string.Concat(desk.Design.Layers.Select(l => l.Name)));

        desk.Select(L("a"));
        desk.Duplicate();
        Assert.Equal((4, 34), (desk.Design.Layers.Count, desk.Primary!.X));
        Assert.Equal(4, desk.Design.Layers.Select(l => l.Id).Distinct().Count());
        desk.Delete();
        Assert.Equal(3, desk.Design.Layers.Count);
    });

    // ── Keeping them ────────────────────────────────────────────────────────

    [Fact]
    public void Designs_are_kept_to_use_them_again()
    {
        var design = Design(Box(1, 2, 3, 4), new TitleLayer { Text = "Ñandú “漢字”" });
        TitleLibrary.Save("Mine ñ", design);
        Assert.True(TitleLibrary.Has("Mine ñ"));
        Assert.Equal(design, TitleLibrary.Load().Single(t => t.Name == "Mine ñ").Design);
        TitleLibrary.Delete("Mine ñ");
        Assert.DoesNotContain(TitleLibrary.Load(), t => t.Name == "Mine ñ");
    }

    [Fact]
    public void Titles_of_the_previous_version_can_still_be_opened()
    {
        using var folder = new TemporaryFolder();
        File.WriteAllText(folder["old.json"], """
            [
              { "$type": "PressPlayTitler.GradientRectangleElement, PressPlayTitler", "Rect": "0,800,1448,195", "GradientStops": { "$values": [ { "Color": "#FF102030", "Offset": 0 }, { "Color": "#00102030", "Offset": 1 } ] }, "StartPoint": "0,0", "EndPoint": "1,0", "Opacity": 0.8 },
              { "$type": "PressPlayTitler.TextElement, PressPlayTitler", "Text": "Rosa Iglesias", "FontFamily": "Arial", "FontSize": 60, "FontColor": "#FFFFFF00", "Position": "724,820", "Alignment": 2, "DropShadow": true, "ShadowColor": "#FF000000", "ShadowOffset": "3,5", "Rotation": 10 },
              { "$type": "PressPlayTitler.EllipseElement, PressPlayTitler", "Center": "100,100", "RadiusX": 50, "RadiusY": 25, "FillColor": "#FFFF0000", "StrokeColor": "#FF00FF00", "StrokeThickness": 3 },
              { "$type": "PressPlayTitler.LineElement, PressPlayTitler", "Start": "300,50", "End": "100,50", "StrokeColor": "#FF0000FF", "StrokeThickness": 6 },
              { "$type": "PressPlayTitler.SvgElement, PressPlayTitler", "Rect": "10,10,80,40", "SvgPath": "C:\\logos\\a.svg" },
              { "$type": "System.Diagnostics.Process, System", "FileName": "calc.exe" }
            ]
            """);
        var design = TitleLibrary.Read(folder["old.json"]);
        Assert.Equal((1448, 995, 5), (design.Width, design.Height, design.Layers.Count));
        var (band, text, oval, line, logo) = (design.Layers[0], design.Layers[1], design.Layers[2], design.Layers[3], design.Layers[4]);
        Assert.Equal((800, 0.8, 0, Color.FromArgb(0, 0x10, 0x20, 0x30)), (band.Y, band.Opacity, band.FillAngle, band.FillEnd));
        Assert.Equal(("Rosa Iglesias", "Arial", 60, Colors.Yellow, 10), (text.Text, text.Font, text.Size, text.Fill, text.Rotation));
        Assert.Equal(724, text.Center.X, 3);
        Assert.Equal((Colors.Black, 3, 5), (text.Shadow, text.ShadowX, text.ShadowY));
        Assert.Equal((50, 75, 100, 50), (oval.X, oval.Y, oval.Width, oval.Height));
        Assert.Equal((100, 47, 200, 6), (line.X, line.Y, line.Width, line.Height));
        Assert.Equal(@"C:\logos\a.svg", logo.ImagePath);
    }

    [Fact]
    public void Pictures_of_a_graphic_can_move_to_another_folder()
    {
        var design = Design(new TitleLayer { Kind = TitleLayerKind.Image, ImagePath = @"C:\a\1.png" }, new TitleLayer { Kind = TitleLayerKind.Image });
        var graphic = new GraphicTrackItem { Kind = GraphicKind.Design, ImagePath = @"C:\a\2.png", Design = design };
        graphic.MoveImages(p => p.Replace(@"C:\a", @"D:\b"));
        Assert.Equal(new[] { @"D:\b\2.png", @"D:\b\1.png" }, graphic.ImagePaths);
        // The one on the timeline is another: the old one may be in the undo list.
        Assert.Equal(@"C:\a\1.png", design.Layers[0].ImagePath);
        var same = graphic.Design;
        graphic.MoveImages(p => p);
        Assert.Same(same, graphic.Design);
    }
}
