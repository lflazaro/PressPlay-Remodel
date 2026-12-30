using System.Windows;
using System.Windows.Controls;
using PressPlay.Audio;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Views;

/// <summary>Clips: their place in the frame, their time and their sound.</summary>
public sealed partial class Inspector
{
    private UIElement ForPicture(TrackItem item)
    {
        var clip = Project.ClipOf(item);
        Head(item.IsImage ? IconKind.Image : IconKind.Video, Palette.Picture, () => item.DisplayName, () => TimesOf(item), Command("show-in-media", style: "SmallTool"), EnabledSwitch(item));
        // A still has nothing to be heard.
        if (item.IsImage && _tab == "sound") _tab = "frame";
        var tabs = item.IsImage ? Tabs(("frame", "Frame", IconKind.Crop), ("look", "Look", IconKind.Palette)) : Tabs(("frame", "Frame", IconKind.Crop), ("look", "Look", IconKind.Palette), ("sound", "Sound", IconKind.Audio));
        if (clip is null or { IsOffline: true })
            return Page(tabs, Offline(clip));
        return _tab switch
        {
            "look" => Page(tabs, ColourSection(item), KeySection(item), IdentitySection(item)),
            "sound" => clip.Info.HasAudio && !item.IsFreezeFrame ? Page(tabs, SoundSections(item)) : Page(tabs, Remark(item.IsFreezeFrame ? "Freeze frames have no sound" : "No sound in this file")),
            _ => Page(tabs, FrameSection(item), MovementSection(item), TimeSection(item), CutSection(item), CropSection(item), OtherShapesSection(item))
        };
    }

    private UIElement ForSound(AudioTrackItem item)
    {
        var role = Project.TrackOf(item)?.Role ?? TrackRole.Voice;
        Head(RundownNames.IconOf(role), Palette.Of(role), () => item.DisplayName, () => TimesOf(item), Command("show-in-media", style: "SmallTool"), EnabledSwitch(item));
        return Project.ClipOf(item) is not { IsOffline: false } ? Page(Offline(Project.ClipOf(item))) : Page(SoundSections(item));
    }

    private UIElement Offline(ProjectClip? clip) => Ui.Card(Ui.Column(8,
        Ui.Row(Ui.Icon(IconKind.Warning, 18, Palette.Warn), Ui.Text("File offline", "Subtitle")),
        Remark(clip is null ? "No longer in the project" : $"{clip.FilePath}"),
        clip is null ? null : Ui.Button("Relink…", () =>
        {
            _session.Select(null);
            Show(clip);
            _commands.Run("clip-relink");
        }, IconKind.Search)));

    // ── Frame ───────────────────────────────────────────────────────────────

    private UIElement FrameSection(TrackItem item)
    {
        var fit = _rows.Choice("Fit", new[] { FitMode.Fit, FitMode.FitBlur, FitMode.Fill, FitMode.Stretch }, m => m switch
        {
            FitMode.Fit => "Fit",
            FitMode.FitBlur => "Fit, blurred sides",
            FitMode.Fill => "Fill",
            _ => "Stretch"
        }, () => item.FitMode, v => Each<TrackItem>(i => i.FitMode = v), "Fit the frame", null);
        var blend = _rows.Choice("Blend", Enum.GetValues<BlendMode>(), BlendNames.NameOf, () => item.BlendMode, v => Each<TrackItem>(i => i.BlendMode = v), "Blending", null);
        var flip = _rows.Switch("Flip horizontally", () => item.FlipHorizontal, v => Each<TrackItem>(i => i.FlipHorizontal = v), "Flip", "Also mirrors signs and plates");
        return Section("Frame", true, Ui.Button(null, ResetPlace, IconKind.Reset, "SmallTool", "Reset"), new[] { fit }.Concat(PlaceRows(item)).Append(blend).Append(flip).ToArray());
    }

    private UIElement CropSection(TrackItem item)
    {
        UIElement Side(string name, Func<TrackItem, double> get, Action<TrackItem, double> set) =>
            _rows.Number(new NumberRow(name, () => get(item) * 100, v => Each<TrackItem>(i => set(i, v / 100)), 0, 90, 0) { Step = "Crop", Suffix = " %", Decimals = 1, Nudge = 0.5 });
        return Section("Crop", false, null,
            Side("Left", i => i.CropLeft, (i, v) => i.CropLeft = v), Side("Right", i => i.CropRight, (i, v) => i.CropRight = v),
            Side("Top", i => i.CropTop, (i, v) => i.CropTop = v), Side("Bottom", i => i.CropBottom, (i, v) => i.CropBottom = v));
    }

    private UIElement OtherShapesSection(TrackItem item) => Section("Vertical export", false, null,
        _rows.Number(new NumberRow("Focus", () => item.FocusX * 100, v => Each<TrackItem>(i => i.FocusX = v / 100), 0, 100, 50) { Step = "Point of interest", Suffix = " %" }),
        Remark("0 keeps the left edge, 100 the right"));

    // ── Movement ────────────────────────────────────────────────────────────

    private UIElement MovementSection(TrackItem item)
    {
        var presets = new WrapPanel();
        foreach (var (name, icon, from, to, pan) in new[]
                 {
                     ("None", IconKind.Picture, 1.0, 1.0, 0.0), ("Zoom in", IconKind.ZoomIn, 1.0, 1.14, 0), ("Zoom out", IconKind.ZoomOut, 1.14, 1.0, 0), ("Pan left", IconKind.ChevronLeft, 1.14, 1.14, 1), ("Pan right", IconKind.ChevronRight, 1.14, 1.14, -1)
                 })
        {
            var button = Ui.Button(name, () => SetMovement(from, to, pan), icon);
            (button.Padding, button.Margin) = (new Thickness(8, 0, 9, 0), new Thickness(0, 0, 5, 5));
            presets.Children.Add(button);
        }

        var count = Ui.Text("", "Small");
        count.VerticalAlignment = VerticalAlignment.Center;
        var kind = Ui.Choice(Enum.GetValues<KeyframeInterpolation>(), KeyframeInterpolation.Linear, i => i switch { KeyframeInterpolation.Linear => "Linear", KeyframeInterpolation.Smooth => "Smooth", _ => "Hold" }, v =>
        {
            if (_rows.IsRefreshing)
                return;
            foreach (var key in KeysNear(item))
                key.Interpolation = v;
            _session.Commit("Interpolation");
        }, "Interpolation");
        kind.MinWidth = 86;
        var keys = Ui.Columns("Auto,Auto,*,Auto,Auto", Ui.Button(null, () => JumpToKey(item, -1), IconKind.KeyframePrevious, "SmallTool", "Previous keyframe"), Ui.Button(null, () => JumpToKey(item, 1), IconKind.KeyframeNext, "SmallTool", "Next keyframe"),
            count.Margin(6, 0, 6, 0), kind, Ui.Button(null, () => SetMovement(1, 1, 0), IconKind.Trash, "SmallTool", "Remove all keyframes"));
        _rows.Follow(() =>
        {
            int number = KeyFrames(item).Count;
            keys.Visibility = number > 0 ? Visibility.Visible : Visibility.Collapsed;
            count.Text = number == 1 ? "1 keyframe" : $"{number} keyframes";
            var here = KeysNear(item).FirstOrDefault();
            kind.IsEnabled = here is not null;
            if (here is not null)
                kind.SelectedItem = kind.Items.Cast<ComboBoxItem>().First(i => Equals(i.Tag, here.Interpolation));
        });
        return Section("Pan and zoom", item.IsImage, null, presets, keys);
    }

    private static List<int> KeyFrames(TrackItem item) => item.Keyframes.Values.SelectMany(c => c.Keys).Select(k => k.Frame).Distinct().Order().ToList();

    /// <summary>The keyframes at the playhead, or the last ones before it.</summary>
    private List<Keyframe> KeysNear(TrackItem item)
    {
        double at = _session.SourceFrameOf(item) + 0.5;
        var before = KeyFrames(item).Where(f => f <= at).ToList();
        return before.Count == 0 ? new List<Keyframe>() : item.Keyframes.Values.Select(c => c.At(before[^1])).OfType<Keyframe>().ToList();
    }

    private void JumpToKey(TrackItem item, int direction)
    {
        if (item.Speed <= 0)
            return;
        int now = _session.Programme.Position;
        var places = KeyFrames(item).Select(f => (int)Math.Round(item.Position + (f - item.Start) / item.Speed)).Where(p => p >= item.Position && p < item.EndPosition);
        var next = direction < 0 ? places.Where(p => p < now).Cast<int?>().LastOrDefault() : places.Where(p => p > now).Cast<int?>().FirstOrDefault();
        if (next is not { } frame)
            return;
        _session.Programme.Pause();
        _session.Programme.Seek(frame);
    }

    /// <summary>The usual way of giving life to a photograph: a slow move that lasts as long as the clip.</summary>
    private void SetMovement(double zoomFrom, double zoomTo, double pan)
    {
        Each<TrackItem>(item =>
        {
            foreach (var property in new[] { nameof(IVisualItem.ScaleX), nameof(IVisualItem.ScaleY), nameof(IVisualItem.TranslateX), nameof(IVisualItem.TranslateY) })
                item.Keyframes.Remove(property);
            if (zoomFrom == 1 && zoomTo == 1 && pan == 0 || item.Speed <= 0)
                return;
            // Without this, a photograph of another shape would show its edges moving.
            if (item is { IsImage: true, FitMode: FitMode.Fit })
                item.FitMode = FitMode.Fill;
            int first = (int)Math.Round(item.Start), last = Math.Max(first + 1, (int)Math.Round(item.SourceEnd) - 1);
            void Animate(string property, double from, double to) => item.Keyframes[property] = new KeyframeCurve(new[] { new Keyframe(first, from), new Keyframe(last, to) });
            if (zoomFrom != zoomTo)
            {
                Animate(nameof(IVisualItem.ScaleX), item.ScaleX * zoomFrom, item.ScaleX * zoomTo);
                Animate(nameof(IVisualItem.ScaleY), item.ScaleY * zoomFrom, item.ScaleY * zoomTo);
                return;
            }
            // Only as far as the enlarged picture reaches.
            double reach = Project.Width * (zoomFrom - 1) / 2 * 0.96;
            Animate(nameof(IVisualItem.ScaleX), item.ScaleX * zoomFrom, item.ScaleX * zoomFrom);
            Animate(nameof(IVisualItem.ScaleY), item.ScaleY * zoomFrom, item.ScaleY * zoomFrom);
            Animate(nameof(IVisualItem.TranslateX), item.TranslateX - reach * pan, item.TranslateX + reach * pan);
        });
        _session.Commit("Pan and zoom");
    }

    // ── Time ────────────────────────────────────────────────────────────────

    private UIElement TimeSection(MediaTrackItem item)
    {
        if (EditorSession.HasFreeLength(item))
            return Section("Time", true, null, LengthRow(item));
        return Section("Time", true, null, SpeedRow(item), item is TrackItem ? Ui.Row(Command("freeze", "Freeze frame")) : null);
    }

    private UIElement SpeedRow(MediaTrackItem item) => _rows.Number(new NumberRow("Speed", () => item.Speed * 100, v => _session.SetSpeed(v / 100), 25, 400, 100)
    {
        Suffix = " %", IsLogarithmic = true, OnlyAtTheEnd = true, Tip = "Keeps the pitch"
    });

    private UIElement FadeRow(string name, MediaTrackItem item, bool isStart)
    {
        double Seconds(TrackItemBase i) => FrameRates.ToSeconds(isStart ? i.FadeInFrame : i.FadeOutFrame, Fps);
        return _rows.Number(new NumberRow(name, () => Seconds(item), v => Each<MediaTrackItem>(i =>
        {
            int frames = Math.Clamp(FrameRates.ToFrames(v, Fps), 0, i.Length);
            if (isStart) (i.FadeInFrame, i.FadeOutFrame) = (frames, Math.Min(i.FadeOutFrame, i.Length - frames));
            else (i.FadeOutFrame, i.FadeInFrame) = (frames, Math.Min(i.FadeInFrame, i.Length - frames));
        }), 0, 5, 0) { Step = "Fade", Decimals = 2, Nudge = 0.04, Suffix = " s" });
    }

    /// <summary>How the clip begins and ends.</summary>
    private UIElement CutSection(MediaTrackItem item)
    {
        bool hasNeighbour = Project.TrackOf(item) is { } track && TimelineEditor.Previous(track, item) is MediaTrackItem;
        int Overlap() => Project.TrackOf(item) is { } t ? TimelineEditor.TransitionLength(t, item) : 0;
        int Usual() => Math.Max(2, FrameRates.ToFrames(_session.Settings.TransitionSeconds, Fps));

        var kinds = new TransitionKind?[] { null }.Concat(item is TrackItem ? Enum.GetValues<TransitionKind>().Cast<TransitionKind?>() : new TransitionKind?[] { TransitionKind.Dissolve });
        var kind = _rows.Choice("Transition", kinds, k => k is { } v ? item is TrackItem ? TransitionNames.NameOf(v) : "Cross-fade" : "None", () => Overlap() > 0 ? item is TrackItem p ? p.Transition : TransitionKind.Dissolve : null,
            v => _session.SetTransition(item, v, Overlap() > 0 ? Overlap() : Usual()), "Transition", null);
        var length = _rows.Number(new NumberRow("Duration", () => FrameRates.ToSeconds(Overlap(), Fps), v => _session.SetTransition(item, item is TrackItem p ? p.Transition : TransitionKind.Dissolve, FrameRates.ToFrames(v, Fps)), 0.08, 3, _session.Settings.TransitionSeconds) { Step = "Transition", Decimals = 2, Nudge = 0.04, Suffix = " s", OnlyAtTheEnd = true });
        _rows.Follow(() => length.Visibility = Overlap() > 0 ? Visibility.Visible : Visibility.Collapsed);

        UIElement? colour = null;
        if (item is TrackItem picture)
        {
            var choice = _rows.Segments("Fade colour", new[] { (FadeColor.Black, "Black", IconKind.None, ""), (FadeColor.White, "White", IconKind.None, "") }, () => picture.FadeColor, v => Each<TrackItem>(i => i.FadeColor = v), "Fade colour");
            _rows.Follow(() => choice.Visibility = picture.FadeInFrame + picture.FadeOutFrame > 0 ? Visibility.Visible : Visibility.Collapsed);
            colour = choice;
        }
        return Section(item is TrackItem ? "Fades and transition" : "Fades", item is not TrackItem, null, hasNeighbour ? kind : null, hasNeighbour ? length : null, FadeRow("Fade in", item, true), FadeRow("Fade out", item, false), colour);
    }

    // ── Sound ───────────────────────────────────────────────────────────────

    private StackPanel SoundSections(MediaTrackItem item)
    {
        double Gain(MediaTrackItem i) => i.VolumeKeyframes.Evaluate(_session.SourceFrameOf(i), i.Volume);
        int Source(MediaTrackItem i) => (int)Math.Round(_session.SourceFrameOf(i));
        var keys = new KeyRow(() => !item.Contains(_session.Programme.Position) ? KeyState.Unavailable : item.VolumeKeyframes.At(Source(item)) is not null ? KeyState.Here : item.VolumeKeyframes.Count > 0 ? KeyState.Animated : KeyState.None, () =>
        {
            bool remove = item.VolumeKeyframes.At(Source(item)) is not null;
            Each<MediaTrackItem>(i =>
            {
                double gain = Gain(i);
                if (!remove) i.VolumeKeyframes.Set(Source(i), gain);
                else if (i.VolumeKeyframes.At(Source(i)) is { } key) i.VolumeKeyframes.Remove(key);
                if (i.VolumeKeyframes.Count == 0) i.Volume = gain;
            });
            _session.Commit(remove ? "Remove volume point" : "Add volume point");
        });
        var volume = _rows.Number(new NumberRow("Volume", () => Decibels.FromGain(Gain(item)), v => Each<MediaTrackItem>(i =>
        {
            if (i.VolumeKeyframes.Count > 0) i.VolumeKeyframes.Set(Source(i), Decibels.ToGain(v));
            else i.Volume = Decibels.ToGain(v);
        }), Decibels.Silence, 12, 0) { Decimals = 1, Nudge = 0.5, Format = Decibels.Format, Parse = Decibels.Parse, Keys = keys });

        var channels = _rows.Choice("Channels", new[] { ChannelMode.Stereo, ChannelMode.Mono, ChannelMode.Left, ChannelMode.Right }, c => c switch
        {
            ChannelMode.Stereo => "Stereo",
            ChannelMode.Mono => "Mono mix",
            ChannelMode.Left => "Left only",
            _ => "Right only"
        }, () => item.Channels, v => Each<MediaTrackItem>(i => i.Channels = v), "Channels", "The good mic is often on one side only");

        var detach = Command("detach-audio", "Detach audio");
        return Ui.Column(0,
            Section("Volume", true, _rows.Switch("Mute", () => item.IsMuted, v => Each<MediaTrackItem>(i => i.IsMuted = v), "Mute"), volume, Ui.Row(Command("match-loudness", "Normalise speech")), channels),
            Section("Voice", true, null,
                _rows.Switch("Noise reduction", () => item.CleanVoice, v => Each<MediaTrackItem>(i => i.CleanVoice = v), "Clean voice", "Rumble, hum and hiss"),
                _rows.Switch("Disguise voice", () => item.DisguiseVoice, v => Each<MediaTrackItem>(i => i.DisguiseVoice = v), "Disguise voice", "For protected sources"),
                Ui.Row(Command("tighten", "Remove pauses"))),
            item is AudioTrackItem ? TimeSection(item) : null,
            item is AudioTrackItem ? CutSection(item) : null,
            item is TrackItem ? Section("Track", false, null, Ui.Row(detach)) : null);
    }
}
