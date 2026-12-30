using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PressPlay.Commands;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Effects;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Views.Panels;

/// <summary>Transitions and treatments of the picture, to click or to drag.</summary>
public sealed class LooksPanel : PanelBase
{
    private readonly TileGrid _looks = new() { Columns = 3 }, _transitions = new() { Columns = 3 };
    private readonly List<(ColorLook Look, Tile Tile)> _tiles = new();
    private readonly TextBlock _of = Remark("");
    private readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private (Guid Item, int Frame) _drawn;
    private int _round;
    private bool _isCorrecting;

    public LooksPanel(EditorSession session, CommandSet commands) : base(session, commands, "Looks and transitions")
    {
        foreach (var kind in Enum.GetValues<TransitionKind>())
        {
            var tile = new Tile(TransitionNames.NameOf(kind), TransitionNames.HelpOf(kind) + "\nClick or drag to a cut", new TransitionPicture(kind)) { Drag = () => new TransitionDrag(TransitionNames.NameOf(kind), kind) };
            tile.Clicked += () => TransitionRequested?.Invoke(kind);
            _transitions.Children.Add(tile);
        }
        foreach (var look in ColorLook.All)
        {
            var tile = new Tile(look.Name, look.Description) { Drag = () => new LookDrag(look.Name, look.ApplyTo) };
            tile.Clicked += () => Apply(look);
            _tiles.Add((look, tile));
            _looks.Children.Add(tile);
        }
        Scroll.Content = Ui.Column(0,
            Section("Transitions", true, _transitions).With(Flat),
            Section("Colour", true, _of, _looks, Ui.Row(Ui.Button("Auto-correct all shots", CorrectAll, IconKind.Wand, tip: "Balance exposure and white shot by shot"))).With(Flat),
            Section("Picture tools", true,
                Tool(IconKind.ChromaKey, "Chroma key", "Replace a green or blue background", "Chroma key"),
                Tool(IconKind.Pixelate, "Hide identity", "Blur a face, plate or document", "Hide identity"),
                Tool(IconKind.Move, "Pan and zoom", "Slow movement over a photo", "Pan and zoom")).With(Flat));
        _later.Tick += (_, _) =>
        {
            _later.Stop();
            Draw();
        };
        session.SelectionChanged += Invalidate;
        session.Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(session.Programme.Position) || !IsVisible || session.Programme.IsPlaying)
                return;
            _later.Stop();
            _later.Start();
        };
    }

    /// <summary>The tiles need the whole width.</summary>
    private static void Flat(Expander section) => ((FrameworkElement)section.Content).Margin = new Thickness(9, 9, 9, 12);

    /// <summary>The user wants a transition at the nearest cut.</summary>
    public event Action<TransitionKind>? TransitionRequested;

    /// <summary>The user wants to work on something of the selected picture. The argument is the name of the section.</summary>
    public event Action<TrackItem, string>? ToolRequested;

    /// <summary>What the looks are applied to: the selected pictures or, if there are none, the one at the playhead.</summary>
    private List<TrackItem> Targets()
    {
        var chosen = Session.Selection.OfType<TrackItem>().ToList();
        if (chosen.Count > 0)
            return chosen;
        int at = Session.Programme.Position;
        var here = Project.Tracks.Where(t => t is { IsVideo: true, IsHidden: false, IsLocked: false }).Select(t => t.ItemAt(at)).OfType<TrackItem>().FirstOrDefault(i => i.IsEnabled);
        return here is null ? new List<TrackItem>() : new List<TrackItem> { here };
    }

    private Button Tool(IconKind icon, string name, string help, string section)
    {
        var words = Ui.Text(help, "Small", wraps: true);
        var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 6, 9, 7), Content = Ui.Columns("Auto,*", Ui.Icon(icon, 22, Palette.AccentLight, new Thickness(0, 0, 12, 0)), Ui.Column(1, Ui.Text(name), words)) };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            if (Targets().FirstOrDefault() is { } item)
                ToolRequested?.Invoke(item, section);
            else
                Session.Notify("Select a picture first.");
        };
        return button;
    }

    private void Apply(ColorLook look)
    {
        var targets = Targets();
        if (targets.Count == 0)
        {
            Session.Notify("Select a picture first.");
            return;
        }
        foreach (var item in targets)
            look.ApplyTo(item);
        Session.Commit($"Look: {look.Name}");
    }

    private async void CorrectAll()
    {
        if (_isCorrecting)
            return;
        var items = Project.Tracks.Where(t => t is { IsVideo: true, IsLocked: false }).SelectMany(t => t.Items).OfType<TrackItem>().Where(i => i.IsEnabled && Project.ClipOf(i) is { Status: MediaStatus.Ready }).ToList();
        if (items.Count == 0)
        {
            Session.Notify("The timeline has no pictures.");
            return;
        }
        _isCorrecting = true;
        try
        {
            var project = Project;
            var found = new List<(TrackItem Item, ColorCorrectionEffect Colour)>();
            foreach (var item in items)
            {
                var clip = project.ClipOf(item)!;
                double middle = FrameRates.ToSeconds((item.Start + item.SourceEnd) / 2, Fps);
                using var picture = await Task.Run(() => ClipPictures.Read(clip.FilePath, clip.Info, middle, 320));
                if (picture is not null) found.Add((item, EffectRenderer.AutoCorrect(picture)));
                if (project != Project) return;
            }
            foreach (var (item, colour) in found)
            {
                if (item.Effect<ColorCorrectionEffect>() is { } old) item.Effects.Remove(old);
                if (!colour.IsNeutral) item.Effects.Add(colour);
            }
            Session.Commit("Auto-correct all shots");
            Session.Notify($"{found.Count} shots corrected.", NoticeKind.Good, "Undo", () => Session.UndoStep());
        }
        catch (Exception ex) when (ex is System.IO.IOException or OpenCvSharp.OpenCVException or OpenCvSharp.OpenCvSharpException)
        {
            Log.Error("Automatic colour", ex);
            Session.Notify($"A picture couldn't be read: {ex.Message}", NoticeKind.Error);
        }
        finally
        {
            _isCorrecting = false;
        }
    }

    protected override void Update()
    {
        var targets = Targets();
        _of.Text = targets.Count switch { 0 => "No picture at the playhead", 1 => $"On “{targets[0].DisplayName}”", _ => $"On the {targets.Count} selected pictures" };
        foreach (var (look, tile) in _tiles)
            tile.IsChosen = targets.Count > 0 && targets.All(look.IsOn);
        Draw();
    }

    /// <summary>Shows each look on the picture of the clip that would get it.</summary>
    private async void Draw()
    {
        if (!IsVisible || Session.Programme.IsPlaying || Targets().FirstOrDefault() is not { } item)
            return;
        var key = (item.InstanceId, item.Contains(Session.Programme.Position) ? (int)Session.SourceFrameOf(item) : -1);
        if (key == _drawn)
            return;
        _drawn = key;
        int round = ++_round;
        try
        {
            using var original = await Session.OriginalPictureOf(item, 240);
            if (original is null || round != _round)
                return;
            foreach (var (look, tile) in _tiles)
            {
                // A picture with nothing but its colour.
                var sample = new TrackItem();
                look.ApplyTo(sample);
                BitmapSource picture;
                if (sample.Effects.Count == 0)
                    picture = ThumbnailService.ToBitmap(original);
                else
                    picture = await Task.Run(() =>
                    {
                        // It keeps, and frees, the picture that it is given.
                        using var graded = EffectRenderer.Apply(original.AddReference(), sample, 0);
                        return ThumbnailService.ToBitmap(graded);
                    });
                if (round != _round)
                    return;
                tile.Picture = picture;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Pictures of the looks", ex);
        }
    }
}
