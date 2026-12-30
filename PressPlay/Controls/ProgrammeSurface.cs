using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Editing;
using PressPlay.Effects;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Themes;
using RenderOptions = PressPlay.Rendering.RenderOptions;

namespace PressPlay.Controls;

/// <summary>
/// The programme viewer: draws the guides and lets the user move, enlarge and turn the selected picture or
/// graphic, or place the mask that hides somebody, directly on the picture.
/// </summary>
public sealed class ProgrammeSurface : ViewerSurface
{
    /// <summary>What a drag is changing.</summary>
    private enum Grip { None, Move, Corner, Horizontal, Vertical, Turn }

    /// <summary>A box in project pixels, turned around its centre.</summary>
    private readonly record struct Box(Point Center, double Width, double Height, double Angle);

    private EditorSession? _session;
    private Grip _grip;
    private Point _start;
    private Box _startBox;
    private readonly Dictionary<string, double> _startValues = new();
    private (double X, double Y, double W, double H) _startMask;
    private MaskSample[] _startTrack = Array.Empty<MaskSample>();
    private bool _hasMoved, _isMask;
    private (bool Vertical, bool Horizontal) _centred;

    /// <summary>The mask being placed. While there is one, the handles belong to it and not to the clip.</summary>
    public IdentityMaskEffect? Mask { get; private set; }

    /// <summary>The user double-clicked a graphic to write in it.</summary>
    public event Action? EditRequested;

    public void Attach(EditorSession session)
    {
        _session = session;
        Engine = session.Programme;
        session.Changed += () =>
        {
            Aspect = session.Project.AspectRatio;
            RefreshOverlay();
        };
        session.SelectionChanged += () =>
        {
            if (Mask is not null && (session.Primary as TrackItem)?.Effects.Contains(Mask) != true)
                Mask = null;
            RefreshOverlay();
        };
        session.Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(session.Programme.IsPlaying))
                RefreshOverlay();
        };
        session.Settings.PropertyChanged += (_, _) => RefreshOverlay();
        FrameShown += () =>
        {
            if (Target is not null)
                RefreshOverlay();
        };
    }

    public void EditMask(IdentityMaskEffect? mask)
    {
        Mask = mask;
        RefreshOverlay();
    }

    // ── What the handles belong to ──────────────────────────────────────────

    private TrackItemBase? Target
    {
        get
        {
            if (_session is not { } session || session.Programme.IsPlaying || session.Primary is not (TrackItem or GraphicTrackItem))
                return null;
            var item = session.Primary!;
            return item.IsEnabled && item.Contains(session.Programme.Position) && session.Project.TrackOf(item) is { IsHidden: false } ? item : null;
        }
    }

    private double SourceFrame(TrackItemBase item)
    {
        int at = _session!.Programme.Position;
        return item is MediaTrackItem media ? media.SourceFrameAt(at) : item.Start + at - item.Position;
    }

    private Box? BoxOf(TrackItemBase item)
    {
        var project = _session!.Project;
        double at = SourceFrame(item);
        if (item is TrackItem picture)
        {
            var place = PlacementOf(picture, at);
            if (Mask is not { } mask)
                return new Box(new Point(place.CenterX, place.CenterY), place.Width, place.Height, place.Rotation);

            // The region is measured on the whole picture, whatever part of it is shown.
            double fullW = place.Width / Math.Max(0.02, 1 - place.CropLeft - place.CropRight), fullH = place.Height / Math.Max(0.02, 1 - place.CropTop - place.CropBottom);
            var region = mask.RegionAt(at);
            double x = place.Flip ? 1 - region.X : region.X, cropLeft = place.Flip ? place.CropRight : place.CropLeft;
            var offset = Turn(new Vector((x - cropLeft) * fullW - place.Width / 2, (region.Y - place.CropTop) * fullH - place.Height / 2), place.Rotation);
            return new Box(new Point(place.CenterX + offset.X, place.CenterY + offset.Y), region.Width * fullW, region.Height * fullH, place.Rotation);
        }

        var graphic = (GraphicTrackItem)item;
        var bounds = _session.Programme.BoundsOf(graphic, project);
        double sx = graphic.Evaluate(nameof(IVisualItem.ScaleX), at), sy = graphic.Evaluate(nameof(IVisualItem.ScaleY), at), angle = graphic.Evaluate(nameof(IVisualItem.Rotation), at);
        var fromCentre = Turn(new Vector((bounds.MidX - project.Width / 2.0) * sx, (bounds.MidY - project.Height / 2.0) * sy), angle);
        return new Box(new Point(project.Width / 2.0 + graphic.Evaluate(nameof(IVisualItem.TranslateX), at) + fromCentre.X, project.Height / 2.0 + graphic.Evaluate(nameof(IVisualItem.TranslateY), at) + fromCentre.Y),
            bounds.Width * Math.Abs(sx), bounds.Height * Math.Abs(sy), angle);
    }

    private Placement PlacementOf(TrackItem picture, double sourceFrame)
    {
        var project = _session!.Project;
        return Placement.Of(picture, project.ClipOf(picture)?.Info ?? new MediaInfo(), sourceFrame, project.Width, project.Height, new RenderOptions { Width = project.Width, Height = project.Height });
    }

    private static Vector Turn(Vector v, double degrees)
    {
        double a = degrees * Math.PI / 180;
        return new Vector(v.X * Math.Cos(a) - v.Y * Math.Sin(a), v.X * Math.Sin(a) + v.Y * Math.Cos(a));
    }

    // ── Drawing ─────────────────────────────────────────────────────────────

    private double Scale => _session is null ? 1 : Picture.Width / _session.Project.Width;
    private Point ToScreen(Point p) => new(Picture.X + p.X * Scale, Picture.Y + p.Y * Scale);

    /// <summary>Corners from the top left, clockwise, on screen.</summary>
    private Point[] CornersOf(Box box) => new[] { new Vector(-1, -1), new Vector(1, -1), new Vector(1, 1), new Vector(-1, 1) }
        .Select(v => ToScreen(box.Center + Turn(new Vector(v.X * box.Width / 2, v.Y * box.Height / 2), box.Angle))).ToArray();

    private static Point Middle(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private Point TurnHandle(Point[] corners)
    {
        var top = Middle(corners[0], corners[1]);
        var up = top - Middle(corners[2], corners[3]);
        if (up.Length < 1) up = new Vector(0, -1);
        up.Normalize();
        var handle = top + up * 24;
        // Full-frame pictures would have it outside the viewer.
        return handle.Y < 12 || handle.X < 12 || handle.X > ActualWidth - 12 ? top - up * 24 : handle;
    }

    private static readonly Pen GuidePen = Frozen(new Pen(Palette.Make("#99FFFFFF"), 1));
    private static readonly Pen GuideShadow = Frozen(new Pen(Palette.Make("#66000000"), 3));
    private static readonly Pen BoxPen = Frozen(new Pen(Palette.AccentLight, 1.5));
    private static readonly Pen MaskPen = Frozen(new Pen(Palette.Warn, 1.8) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) });
    private static readonly Pen SnapPen = Frozen(new Pen(Palette.Accent, 1));

    private static Pen Frozen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }

    protected override void DrawOverlay(DrawingContext context)
    {
        if (_session is not { } session || Picture.Width < 20)
            return;
        DrawGuides(context, session);
        if (Target is not { } item || BoxOf(item) is not { } box)
            return;

        var corners = CornersOf(box);
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(corners[0], false, true);
            g.PolyLineTo(corners[1..], true, false);
        }
        shape.Freeze();

        if (Mask is { } mask)
        {
            if (mask.Shape == MaskShape.Ellipse)
            {
                context.PushTransform(new RotateTransform(box.Angle, ToScreen(box.Center).X, ToScreen(box.Center).Y));
                context.DrawEllipse(null, MaskPen, ToScreen(box.Center), box.Width / 2 * Scale, box.Height / 2 * Scale);
                context.Pop();
            }
            else
                context.DrawGeometry(null, MaskPen, shape);
        }
        else
            context.DrawGeometry(null, BoxPen, shape);

        if (_centred.Vertical)
            context.DrawLine(SnapPen, new Point(Picture.X + Picture.Width / 2, Picture.Top), new Point(Picture.X + Picture.Width / 2, Picture.Bottom));
        if (_centred.Horizontal)
            context.DrawLine(SnapPen, new Point(Picture.Left, Picture.Y + Picture.Height / 2), new Point(Picture.Right, Picture.Y + Picture.Height / 2));

        foreach (var corner in corners)
            DrawHandle(context, corner);
        if (Mask is not null)
            for (int i = 0; i < 4; i++)
                DrawHandle(context, Middle(corners[i], corners[(i + 1) % 4]), 3.5);
        else
        {
            var turn = TurnHandle(corners);
            context.DrawLine(BoxPen, Middle(corners[0], corners[1]), turn);
            context.DrawEllipse(Palette.AccentLight, GuideShadow, turn, 4.5, 4.5);
        }
    }

    private static void DrawHandle(DrawingContext context, Point at, double radius = 4.5)
    {
        context.DrawEllipse(Palette.Shade, null, at, radius + 1.5, radius + 1.5);
        context.DrawEllipse(Brushes.White, null, at, radius, radius);
    }

    private void DrawGuides(DrawingContext context, EditorSession session)
    {
        var p = Picture;
        if (session.Settings.ShowSafeAreas)
        {
            // EBU R 95: 3.5 % at each side for action, 5 % for graphics.
            foreach (double margin in new[] { 0.035, 0.05 })
            {
                var area = new Rect(p.X + p.Width * margin, p.Y + p.Height * margin, p.Width * (1 - 2 * margin), p.Height * (1 - 2 * margin));
                context.DrawRectangle(null, GuideShadow, area);
                context.DrawRectangle(null, GuidePen, area);
            }
            var c = new Point(p.X + p.Width / 2, p.Y + p.Height / 2);
            context.DrawLine(GuidePen, c + new Vector(-9, 0), c + new Vector(9, 0));
            context.DrawLine(GuidePen, c + new Vector(0, -9), c + new Vector(0, 9));
        }

        double? shape = session.Settings.GuideShape switch { "9:16" => 9.0 / 16, "1:1" => 1, "4:5" => 0.8, _ => null };
        if (shape is { } ratio && Math.Abs(ratio - session.Project.AspectRatio) > 0.01)
        {
            double w = Math.Min(p.Width, p.Height * ratio), h = w / ratio;
            var kept = new Rect(p.X + (p.Width - w) / 2, p.Y + (p.Height - h) / 2, w, h);
            var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(p), new RectangleGeometry(kept));
            context.DrawGeometry(Palette.Shade, null, outside);
            context.DrawRectangle(null, GuidePen, kept);
        }
    }

    // ── Mouse ───────────────────────────────────────────────────────────────

    private (Grip Grip, Cursor Cursor) HandleAt(Point at)
    {
        if (Target is not { } item || BoxOf(item) is not { } box)
            return (Grip.None, Cursors.Arrow);
        var corners = CornersOf(box);
        for (int i = 0; i < 4; i++)
            if ((corners[i] - at).Length < 11)
                return (Grip.Corner, (i % 2 == 0) == (Math.Abs(box.Angle % 180) < 45 || Math.Abs(box.Angle % 180) > 135) ? Cursors.SizeNWSE : Cursors.SizeNESW);
        if (Mask is not null)
        {
            for (int i = 0; i < 4; i++)
                if ((Middle(corners[i], corners[(i + 1) % 4]) - at).Length < 10)
                    return i % 2 == 0 ? (Grip.Vertical, Cursors.SizeNS) : (Grip.Horizontal, Cursors.SizeWE);
        }
        else if ((TurnHandle(corners) - at).Length < 11)
            return (Grip.Turn, Cursors.Hand);

        return IsInside(box, at) ? (Grip.Move, Cursors.SizeAll) : (Grip.None, Cursors.Arrow);
    }

    private bool IsInside(Box box, Point screen)
    {
        var local = Turn((screen - ToScreen(box.Center)) / Scale, -box.Angle);
        return Math.Abs(local.X) <= box.Width / 2 && Math.Abs(local.Y) <= box.Height / 2;
    }

    /// <summary>The item seen at a point, looking from the front.</summary>
    private TrackItemBase? ItemAt(Point at)
    {
        var session = _session!;
        foreach (var track in session.Project.Tracks.Where(t => t.IsVideo && !t.IsHidden && !t.IsLocked))
            if (track.ItemAt(session.Programme.Position) is { IsEnabled: true } item && item is TrackItem or GraphicTrackItem && item is not null)
            {
                var box = item is TrackItem picture && PlacementOf(picture, SourceFrame(picture)) is var place
                    ? new Box(new Point(place.CenterX, place.CenterY), place.Width, place.Height, place.Rotation)
                    : BoxOf(item);
                if (box is { } b && IsInside(b, at))
                    return item;
            }
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_session is not { } session)
            return;
        var at = e.GetPosition(this);
        if (e.ClickCount == 2 && session.Primary is GraphicTrackItem)
        {
            EditRequested?.Invoke();
            return;
        }

        var (grip, _) = HandleAt(at);
        // Whatever is in front gets the click, except while placing a mask.
        if (Mask is null && grip is Grip.None or Grip.Move && Picture.Contains(at) && !session.Programme.IsPlaying && ItemAt(at) is { } front && front != session.Primary)
        {
            session.Select(front);
            grip = HandleAt(at).Grip;
        }
        if (grip == Grip.None || Target is not { } item || BoxOf(item) is not { } box)
            return;

        _grip = grip;
        _start = at;
        _startBox = box;
        _hasMoved = false;
        _isMask = Mask is not null;
        _startValues.Clear();
        double source = SourceFrame(item);
        foreach (var property in Animatable.Properties)
            _startValues[property] = ((IVisualItem)item).Evaluate(property, source);
        if (Mask is { } mask)
        {
            var region = mask.RegionAt(source);
            _startMask = (region.X, region.Y, region.Width, region.Height);
            _startTrack = mask.Track.ToArray();
        }
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_grip == Grip.None)
        {
            if (!IsPicking)
                Cursor = HandleAt(at).Cursor;
            return;
        }
        if (Target is not { } item || _session is not { } session)
            return;
        if (!_hasMoved && (at - _start).Length < 3)
            return;
        _hasMoved = true;
        if (_isMask)
            DragMask(item, at);
        else
            DragItem((IVisualItem)item, SourceFrame(item), at, session.Project);
        session.Touch();
        RefreshOverlay();
    }

    private void DragItem(IVisualItem item, double source, Point at, Project project)
    {
        int frame = (int)Math.Round(source);
        void Put(string property, double value) => item.SetAt(property, value, frame);
        var centre = ToScreen(_startBox.Center);
        switch (_grip)
        {
            case Grip.Move:
            {
                var moved = (at - _start) / Scale;
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                    moved = Math.Abs(moved.X) > Math.Abs(moved.Y) ? new Vector(moved.X, 0) : new Vector(0, moved.Y);
                // Centring by hand is hopeless; within a few pixels it happens by itself.
                double reach = 7 / Scale, toCentreX = project.Width / 2.0 - (_startBox.Center.X + moved.X), toCentreY = project.Height / 2.0 - (_startBox.Center.Y + moved.Y);
                bool free = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                _centred = (!free && Math.Abs(toCentreX) < reach, !free && Math.Abs(toCentreY) < reach);
                if (_centred.Vertical) moved.X += toCentreX;
                if (_centred.Horizontal) moved.Y += toCentreY;
                Put(nameof(IVisualItem.TranslateX), Math.Round(_startValues[nameof(IVisualItem.TranslateX)] + moved.X, 1));
                Put(nameof(IVisualItem.TranslateY), Math.Round(_startValues[nameof(IVisualItem.TranslateY)] + moved.Y, 1));
                break;
            }
            case Grip.Corner:
            {
                double ratio = Math.Max(0.02, (at - centre).Length / Math.Max(1, (_start - centre).Length));
                double x = _startValues[nameof(IVisualItem.ScaleX)], y = _startValues[nameof(IVisualItem.ScaleY)];
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Math.Abs(Math.Abs(x) * ratio - 1) < 0.025)
                    ratio = 1 / Math.Abs(x);
                Put(nameof(IVisualItem.ScaleX), Math.Round(x * ratio, 3));
                Put(nameof(IVisualItem.ScaleY), Math.Round(y * ratio, 3));
                if (item is GraphicTrackItem)
                {
                    // Graphics grow from the centre of the frame; keep the graphic itself where it is.
                    var fromCentre = new Vector(_startBox.Center.X - project.Width / 2.0 - _startValues[nameof(IVisualItem.TranslateX)], _startBox.Center.Y - project.Height / 2.0 - _startValues[nameof(IVisualItem.TranslateY)]);
                    Put(nameof(IVisualItem.TranslateX), Math.Round(_startValues[nameof(IVisualItem.TranslateX)] + fromCentre.X * (1 - ratio), 1));
                    Put(nameof(IVisualItem.TranslateY), Math.Round(_startValues[nameof(IVisualItem.TranslateY)] + fromCentre.Y * (1 - ratio), 1));
                }
                break;
            }
            case Grip.Turn:
            {
                Vector from = _start - centre, to = at - centre;
                double angle = _startValues[nameof(IVisualItem.Rotation)] + Vector.AngleBetween(from, to);
                double nearest = Math.Round(angle / 45) * 45;
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Math.Abs(angle - nearest) < 3)
                    angle = nearest;
                Put(nameof(IVisualItem.Rotation), Math.Round(angle, 1));
                break;
            }
        }
    }

    private void DragMask(TrackItemBase item, Point at)
    {
        if (Mask is not { } mask || item is not TrackItem picture)
            return;
        var place = PlacementOf(picture, SourceFrame(item));
        double fullW = place.Width / Math.Max(0.02, 1 - place.CropLeft - place.CropRight), fullH = place.Height / Math.Max(0.02, 1 - place.CropTop - place.CropBottom);
        var moved = Turn((at - _start) / Scale, -place.Rotation);
        if (place.Flip) moved.X = -moved.X;
        var (x, y, w, h) = _startMask;
        var from = Turn((_start - ToScreen(_startBox.Center)) / Scale, -place.Rotation);
        var to = Turn((at - ToScreen(_startBox.Center)) / Scale, -place.Rotation);
        double growX = Math.Abs(to.X) / Math.Max(1, Math.Abs(from.X)), growY = Math.Abs(to.Y) / Math.Max(1, Math.Abs(from.Y));
        switch (_grip)
        {
            case Grip.Move: (x, y) = (x + moved.X / fullW, y + moved.Y / fullH); break;
            case Grip.Corner: (w, h) = (w * growX, h * growY); break;
            case Grip.Horizontal: w *= growX; break;
            case Grip.Vertical: h *= growY; break;
        }
        mask.Place((int)Math.Round(SourceFrame(item)), Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1), Math.Clamp(w, 0.02, 1.5), Math.Clamp(h, 0.02, 1.5), _startTrack);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_grip == Grip.None)
            return;
        var grip = _grip;
        _grip = Grip.None;
        _centred = default;
        ReleaseMouseCapture();
        if (_hasMoved)
            _session?.Commit(_isMask ? "Place mask" : grip switch { Grip.Move => "Move in the frame", Grip.Turn => "Rotate", _ => "Resize" });
        RefreshOverlay();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_grip != Grip.None && _hasMoved)
            _session?.Commit("Move in the frame");
        _grip = Grip.None;
    }
}
