using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Effects;

public enum MaskMode
{
    Pixelate,
    Blur,
    /// <summary>Opaque. The only safe choice for number plates and documents.</summary>
    Solid
}

public enum MaskShape
{
    Ellipse,
    Rectangle
}

/// <summary>Where the mask is at a source frame. Fractions of the picture; X and Y are the centre.</summary>
public readonly record struct MaskSample(int Frame, double X, double Y, double Width, double Height);

/// <summary>
/// Hides a face, a number plate or a document. The region lives in the clip's own picture, so it follows
/// when the clip is moved or scaled, and it can carry a motion track.
/// </summary>
public sealed partial class IdentityMaskEffect : EffectBase
{
    [ObservableProperty]
    private MaskMode _mode = MaskMode.Pixelate;

    [ObservableProperty]
    private MaskShape _shape = MaskShape.Ellipse;

    /// <summary>0 … 1. Even 0 leaves too few blocks to recognise a face.</summary>
    [ObservableProperty]
    private double _strength = 0.5;

    [ObservableProperty]
    private double _centerX = 0.5;

    [ObservableProperty]
    private double _centerY = 0.35;

    [ObservableProperty]
    private double _width = 0.22;

    [ObservableProperty]
    private double _height = 0.4;

    /// <summary>Hides everything except the region.</summary>
    [ObservableProperty]
    private bool _invert;

    /// <summary>Positions recorded by motion tracking, ordered by source frame. Empty = fixed region.</summary>
    public List<MaskSample> Track { get; set; } = new();

    [JsonIgnore]
    public override string DisplayName => "Protect identity";

    [JsonIgnore]
    public override bool IsActive => IsEnabled;

    public MaskSample RegionAt(double sourceFrame)
    {
        if (Track.Count == 0)
            return new MaskSample(0, CenterX, CenterY, Width, Height);
        if (sourceFrame <= Track[0].Frame)
            return Track[0];
        if (sourceFrame >= Track[^1].Frame)
            return Track[^1];

        int lo = 0, hi = Track.Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (Track[mid].Frame <= sourceFrame) lo = mid;
            else hi = mid;
        }

        var a = Track[lo];
        var b = Track[hi];
        double t = (sourceFrame - a.Frame) / (b.Frame - a.Frame);
        return new MaskSample(a.Frame,
            a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
            a.Width + (b.Width - a.Width) * t, a.Height + (b.Height - a.Height) * t);
    }

    /// <summary>Frames over which a correction by hand fades into the recorded track.</summary>
    private const int CorrectionReach = 12;

    /// <summary>
    /// Puts the region somewhere at a source frame. With a recorded track, the frames around it follow, so the
    /// mask doesn't jump back a moment later.
    /// </summary>
    /// <param name="before">The track as it was when the user started dragging.</param>
    public void Place(int frame, double x, double y, double width, double height, IReadOnlyList<MaskSample>? before = null)
    {
        if (Track.Count == 0)
        {
            (CenterX, CenterY, Width, Height) = (x, y, width, height);
            return;
        }
        if (before is not null)
            Track = new List<MaskSample>(before);
        var old = RegionAt(frame);
        var (dx, dy, kw, kh) = (x - old.X, y - old.Y, width / Math.Max(0.001, old.Width), height / Math.Max(0.001, old.Height));
        for (int i = 0; i < Track.Count; i++)
        {
            var s = Track[i];
            double weight = Math.Max(0, 1 - Math.Abs(s.Frame - frame) / (double)(CorrectionReach + 1));
            Track[i] = new MaskSample(s.Frame, s.X + dx * weight, s.Y + dy * weight, s.Width * (1 + (kw - 1) * weight), s.Height * (1 + (kh - 1) * weight));
        }
        int at = Track.FindIndex(s => s.Frame >= frame);
        if (at < 0 || Track[at].Frame != frame)
            Track.Insert(at < 0 ? Track.Count : at, new MaskSample(frame, x, y, width, height));
    }

    public override EffectBase Clone()
    {
        var copy = (IdentityMaskEffect)base.Clone();
        copy.Track = new List<MaskSample>(Track);
        return copy;
    }
}
