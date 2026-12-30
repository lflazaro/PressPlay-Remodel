using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Effects;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>What is done to the picture: colour, chroma key and hiding identities.</summary>
public sealed partial class Inspector
{
    private static T Ensure<T>(TrackItem item) where T : EffectBase, new()
    {
        if (item.Effect<T>() is { } existing)
            return existing;
        var effect = new T();
        item.Effects.Add(effect);
        return effect;
    }

    // ── Colour ──────────────────────────────────────────────────────────────

    private UIElement ColourSection(TrackItem item)
    {
        ColorCorrectionEffect? Colour() => item.Effect<ColorCorrectionEffect>();
        UIElement Row(string name, Func<ColorCorrectionEffect, double> get, Action<ColorCorrectionEffect, double> set, double min, double max, double usual, string suffix = "", string? tip = null) =>
            _rows.Number(new NumberRow(name, () => Colour() is { } c ? get(c) : usual, v => Each<TrackItem>(i => set(Ensure<ColorCorrectionEffect>(i), v)), min, max, usual) { Suffix = suffix, Tip = tip });

        var use = Ui.Toggle(IconKind.EyeOff, "Before / after", Colour()?.IsEnabled != false, isOn =>
        {
            Each<TrackItem>(i => { if (i.Effect<ColorCorrectionEffect>() is { } c) c.IsEnabled = isOn; });
            _session.Commit("Colour on or off");
        });
        Look.SetCheckedIcon(use, IconKind.Eye);
        var reset = Ui.Button(null, () =>
        {
            Each<TrackItem>(i => { if (i.Effect<ColorCorrectionEffect>() is { } c) i.Effects.Remove(c); });
            _session.Commit("Original colour");
        }, IconKind.Reset, "SmallTool", "Reset");
        var auto = Ui.Button("Auto colour", CorrectColour, IconKind.Wand, tip: "From the frame at the playhead");
        _rows.Follow(() =>
        {
            var c = Colour();
            use.IsChecked = c?.IsEnabled != false;
            use.Visibility = reset.Visibility = c is { IsNeutral: false } ? Visibility.Visible : Visibility.Hidden;
        });
        return Section("Colour", true, Ui.Row(use, reset),
            Ui.Row(auto),
            Row("Brightness", c => c.Brightness, (c, v) => c.Brightness = v, -100, 100, 0),
            Row("Contrast", c => c.Contrast * 100, (c, v) => c.Contrast = v / 100, 0, 200, 100, " %"),
            // The model keeps the gamma: a higher number is darker, the opposite of what one expects.
            Row("Midtones", c => -Math.Log2(c.Gamma) * 100, (c, v) => c.Gamma = Math.Pow(2, -v / 100), -100, 100, 0, tip: "Opens backlit faces"),
            Row("Temperature", c => c.Temperature, (c, v) => c.Temperature = v, -100, 100, 0, tip: "Cooler or warmer"),
            Row("Tint", c => c.Tint, (c, v) => c.Tint = v, -100, 100, 0, tip: "Right removes fluorescent green"),
            Row("Saturation", c => c.Saturation * 100, (c, v) => c.Saturation = v / 100, 0, 200, 100, " %", null),
            _rows.Colour("Colour wash", () => Colour() is { TintStrength: > 0.001 } c ? c.TintColor : null, v => Each<TrackItem>(i => Ensure<ColorCorrectionEffect>(i).TintColor = v ?? Colors.White), () => Colors.White, "none", new[] { Color.FromRgb(0xF2, 0xD3, 0xA0), Color.FromRgb(0xA9, 0xC8, 0xF0) }));
    }

    private async void CorrectColour()
    {
        foreach (var item in Chosen<TrackItem>().ToList())
        {
            using var picture = await _session.OriginalPictureOf(item);
            if (picture is null)
                continue;
            var found = EffectRenderer.AutoCorrect(picture);
            var colour = Ensure<ColorCorrectionEffect>(item);
            (colour.Brightness, colour.Contrast, colour.Gamma, colour.Temperature, colour.Tint, colour.IsEnabled) = (found.Brightness, found.Contrast, found.Gamma, found.Temperature, found.Tint, true);
            colour.Saturation = found.Saturation;
        }
        _session.Commit("Automatic colour");
    }

    // ── Chroma key ──────────────────────────────────────────────────────────

    private UIElement KeySection(TrackItem item)
    {
        // Always asked to the clip: undo and opening a project replace the effect.
        ChromaKeyEffect? Key() => item.Effect<ChromaKeyEffect>();
        UIElement Row(string name, Func<ChromaKeyEffect, double> get, Action<ChromaKeyEffect, double> set, double usual, string tip) =>
            _rows.Number(new NumberRow(name, () => Key() is { } k ? get(k) * 100 : usual * 100, v => Each<TrackItem>(i => { if (i.Effect<ChromaKeyEffect>() is { } k) set(k, v / 100); }), 0, 100, usual * 100) { Suffix = " %", Tip = tip });

        var use = Ui.Check("", Key()?.IsEnabled == true, isOn => UseKey(item, isOn), null, isSwitch: true);
        AutomationProperties.SetName(use, "Chroma key");
        var hint = Remark("Replaces a green or blue background");
        var below = Ui.Column(6, Remark("Nothing underneath yet"), Ui.Row(Ui.Button("Move clip up", RaiseClip, IconKind.Insert, tip: "Leaves its track free for the background")));
        var matte = _rows.Switch("Show matte", () => Key()?.ShowMatte == true, isOn =>
        {
            if (Key() is { } k) k.ShowMatte = isOn;
            _session.Touch();
        }, tip: "White stays, black goes");
        var rows = Ui.Column(8,
            _rows.Colour("Background", () => Key()?.KeyColor, v => Each<TrackItem>(i => { if (i.Effect<ChromaKeyEffect>() is { } k) k.KeyColor = v ?? ChromaKeyEffect.DefaultKey; }), () => ChromaKeyEffect.DefaultKey, "chroma green", new[] { ChromaKeyEffect.DefaultKey, Color.FromRgb(0, 71, 187) }, () => PickKey(item)),
            Ui.Row(Ui.Button("Pick", () => PickKey(item), IconKind.Eyedropper, tip: "Click the background in the viewer"), Ui.Button("Auto detect", () => FindKey(item), IconKind.Wand, tip: null)),
            Row("Tolerance", k => k.Tolerance, (k, v) => k.Tolerance = v, 0.5, "Raise for creases and shadows"),
            Row("Softness", k => k.Softness, (k, v) => k.Softness = v, 0.5, "Hair and moving edges"),
            Row("Spill", k => k.SpillSuppression, (k, v) => k.SpillSuppression = v, 0.8, "Cleans skin and clothes"),
            Row("Choke", k => k.EdgeShrink, (k, v) => k.EdgeShrink = v, 0.1, "Removes a coloured outline"),
            matte, below);
        _rows.Follow(() =>
        {
            bool isOn = Key()?.IsEnabled == true;
            use.IsChecked = isOn;
            hint.Visibility = isOn ? Visibility.Collapsed : Visibility.Visible;
            rows.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
            below.Visibility = isOn && !HasBackground(item) ? Visibility.Visible : Visibility.Collapsed;
        });
        return Section("Chroma key", Key() is not null, use, hint, rows);
    }

    private void UseKey(TrackItem item, bool isOn)
    {
        bool isNew = isOn && item.Effect<ChromaKeyEffect>() is null;
        Each<TrackItem>(i =>
        {
            if (isOn) Ensure<ChromaKeyEffect>(i).IsEnabled = true;
            else if (i.Effect<ChromaKeyEffect>() is { } key) key.IsEnabled = false;
        });
        _session.Commit(isOn ? "Chroma key" : "Remove chroma key");
        OpenSection("Chroma key");
        if (isNew)
            FindKey(item);
    }

    private async void FindKey(TrackItem item)
    {
        using var picture = await _session.OriginalPictureOf(item);
        if (picture is null || EffectRenderer.DetectKeyColor(picture) is not { } colour)
        {
            _session.Notify("No green or blue found. Pick the colour in the viewer.");
            return;
        }
        Each<TrackItem>(i => { if (i.Effect<ChromaKeyEffect>() is { } key) key.KeyColor = colour; });
        _session.Commit("Background colour");
    }

    private void PickKey(TrackItem item)
    {
        // With the key working there would be nothing left to click on.
        void Suspend(bool isSuspended)
        {
            Each<TrackItem>(i => { if (i.Effect<ChromaKeyEffect>() is { } key) key.IsSuspended = isSuspended; });
            _session.Touch();
        }
        Suspend(true);
        _viewer.PickColor("Click the background", (colour, _) =>
        {
            Suspend(false);
            Each<TrackItem>(i => { if (i.Effect<ChromaKeyEffect>() is { } key) key.KeyColor = colour; });
            _session.Commit("Background colour");
        }, () =>
        {
            foreach (var i in Project.AllItems.OfType<TrackItem>())
                if (i.Effect<ChromaKeyEffect>() is { } key) key.IsSuspended = false;
            _session.Touch();
        });
    }

    private bool HasBackground(TrackItem item)
    {
        int index = Project.TrackOf(item) is { } track ? Project.Tracks.IndexOf(track) : -1;
        return Project.Tracks.Skip(index + 1).Any(t => t is { IsVideo: true, IsHidden: false } && t.Items.Any(i => i.IsEnabled && i.Overlaps(item.Position, item.EndPosition)));
    }

    private void RaiseClip()
    {
        foreach (var item in Chosen<TrackItem>().ToList())
        {
            if (Project.TrackOf(item) is not { } from)
                continue;
            var above = Project.Tracks.Take(Project.Tracks.IndexOf(from)).LastOrDefault(t => t is { Role: TrackRole.Picture, IsVideo: true, IsLocked: false } && t.IsFree(item.Position, item.EndPosition)) ?? Project.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
            _session.Editor.Move(new[] { ((TrackItemBase)item, above, item.Position) });
            _session.ActiveTrack = from;
        }
        _session.CommitEdit("Raise the clip");
        _session.Notify("Now add the background on the track below.");
    }

    /// <summary>Opens the section where something is done to a picture.</summary>
    public void ShowTool(TrackItem item, string section)
    {
        _session.Select(item);
        _tab = section is "Pan and zoom" ? "frame" : "look";
        OpenSections[section] = true;
        _shown = "";
        Update();
        UpdateLayout();
        SectionsOf(_scroll.Content).FirstOrDefault(s => AutomationProperties.GetName(s) == section)?.BringIntoView();
    }

    private void OpenSection(string title)
    {
        OpenSections[title] = true;
        foreach (var section in SectionsOf(_scroll.Content))
            if (AutomationProperties.GetName(section) == title)
                section.IsExpanded = true;
    }

    private static IEnumerable<Expander> SectionsOf(object? page) => page is Panel panel ? panel.Children.OfType<Expander>().Concat(panel.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Expander>())) : Enumerable.Empty<Expander>();

    // ── Hiding somebody ─────────────────────────────────────────────────────

    private CancellationTokenSource? _following;

    private void StopPlacing()
    {
        _following?.Cancel();
        if (_viewer.Programme.Mask is { } mask && (_session.Primary as TrackItem)?.Effects.Contains(mask) != true)
            _viewer.Programme.EditMask(null);
        foreach (var item in Project.AllItems.OfType<TrackItem>())
            if (item != _session.Primary && item.Effect<ChromaKeyEffect>() is { ShowMatte: true } key)
            {
                key.ShowMatte = false;
                _session.Touch();
            }
    }

    private UIElement IdentitySection(TrackItem item)
    {
        var masks = item.Effects.OfType<IdentityMaskEffect>().ToList();
        var clip = Project.ClipOf(item);
        var add = Ui.Button(masks.Count == 0 ? "Add mask" : "Add another mask", () => AddMask(item), IconKind.Pixelate, tip: "Then place it in the viewer");
        var content = new List<UIElement?>();
        if (clip?.IsSensitive == true && masks.Count == 0)
            content.Add(Ui.Row(Ui.Icon(IconKind.Shield, 16, Palette.Warn), Remark("Protected source: add a mask")));
        content.AddRange(masks.Select((_, i) => MaskCard(item, i, masks.Count)));
        content.Add(Ui.Row(add));
        if (masks.Count > 0 && clip?.Info.HasAudio == true)
            content.Add(_rows.Switch("Disguise voice", () => item.DisguiseVoice, v => Each<TrackItem>(i => i.DisguiseVoice = v), "Disguise voice", null));
        return Section("Hide identity", masks.Count > 0 || clip?.IsSensitive == true, null, content.ToArray());
    }

    private void AddMask(TrackItem item)
    {
        var mask = new IdentityMaskEffect();
        item.Effects.Add(mask);
        _session.Commit("Hide identity");
        OpenSections["Hide identity"] = true;
        Update();
        _viewer.ShowStory();
        _viewer.Programme.EditMask(mask);
        _rows.Refresh();
    }

    private UIElement MaskCard(TrackItem item, int index, int count)
    {
        IdentityMaskEffect? Mask() => item.Effects.OfType<IdentityMaskEffect>().ElementAtOrDefault(index);
        void Set(Action<IdentityMaskEffect> change) { if (Mask() is { } m) change(m); }

        var place = Ui.Toggle(IconKind.Move, "Edit in the viewer", false, isOn =>
        {
            if (isOn) _viewer.ShowStory();
            _viewer.Programme.EditMask(isOn ? Mask() : null);
            _rows.Refresh();
        }, text: "Edit", style: "ToolToggle");
        var use = Ui.Toggle(IconKind.EyeOff, "Enable mask", true, isOn =>
        {
            Set(m => m.IsEnabled = isOn);
            _session.Commit("Hide identity");
        });
        Look.SetCheckedIcon(use, IconKind.Eye);
        var remove = Ui.Button(null, () =>
        {
            if (Mask() is { } m) item.Effects.Remove(m);
            _session.Commit("Stop hiding");
        }, IconKind.Trash, "SmallTool", "Remove");

        var progress = new ProgressBar { Minimum = 0, Maximum = 1, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        var state = Remark("");
        var cancel = Ui.Button("Stop", () => _following?.Cancel(), IconKind.Close);
        var busy = Ui.Column(6, progress, Ui.Row(cancel, Remark("Tracking…")));
        var both = Ui.Button("Track motion", () => Follow(item, index, 0, busy, progress), IconKind.Target, tip: "Both ways from the playhead");
        var again = Ui.Row(Ui.Button("Back", () => Follow(item, index, -1, busy, progress), IconKind.ChevronLeft, tip: "Track again from the playhead"), Ui.Button("Forward", () => Follow(item, index, 1, busy, progress), IconKind.ChevronRight, tip: "Track again from the playhead"),
            Ui.Button(null, () =>
            {
                Set(m =>
                {
                    var here = m.RegionAt(_session.SourceFrameOf(item));
                    m.Track = new List<MaskSample>();
                    (m.CenterX, m.CenterY, m.Width, m.Height) = (here.X, here.Y, here.Width, here.Height);
                });
                _session.Commit("Clear tracking");
            }, IconKind.Reset, "SmallTool", "Clear tracking"));
        _rows.Follow(() =>
        {
            var mask = Mask();
            use.IsChecked = mask?.IsEnabled == true;
            place.IsChecked = mask is not null && _viewer.Programme.Mask == mask;
            bool isFollowing = _following is not null && busy.Tag is true, isMoving = mask?.Track.Count > 0;
            busy.Visibility = isFollowing ? Visibility.Visible : Visibility.Collapsed;
            both.Visibility = !isFollowing && !isMoving && !item.IsImage && item.Speed > 0 ? Visibility.Visible : Visibility.Collapsed;
            again.Visibility = state.Visibility = !isFollowing && isMoving ? Visibility.Visible : Visibility.Collapsed;
            if (isMoving)
            {
                // Beyond what was followed the mask stays still, and that is where a face gets uncovered.
                bool isWhole = mask!.Track[0].Frame <= item.Start + 2 && mask.Track[^1].Frame >= item.SourceEnd - 3;
                state.Text = isWhole ? "Tracked end to end. Watch it once." : "Tracked only in part. Go where it is lost, move it and track again.";
                state.Foreground = isWhole ? Palette.TextFaint : Palette.Warn;
            }
        });
        var title = Ui.Text(count > 1 ? $"Mask {index + 1}" : "Mask", "Label");
        title.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Card(Ui.Column(8,
            Ui.Columns("*,Auto,Auto,Auto", title, place.Margin(0, 0, 6, 0), use, remove),
            _rows.Segments("", new[] { (MaskMode.Pixelate, "Pixelate", IconKind.None, ""), (MaskMode.Blur, "Blur", IconKind.None, ""), (MaskMode.Solid, "Solid", IconKind.None, "Safest for plates and documents") }, () => Mask()?.Mode ?? MaskMode.Pixelate, v => Set(m => m.Mode = v), "Kind of mask"),
            _rows.Segments("", new[] { (MaskShape.Ellipse, "Oval", IconKind.None, "Faces"), (MaskShape.Rectangle, "Box", IconKind.None, "Plates, screens, papers") }, () => Mask()?.Shape ?? MaskShape.Ellipse, v => Set(m => m.Shape = v), "Shape of the mask"),
            _rows.Number(new NumberRow("Strength", () => (Mask()?.Strength ?? 0.5) * 100, v => Set(m => m.Strength = v / 100), 0, 100, 50) { Step = "Strength of the mask", Suffix = " %" }),
            _rows.Switch("Invert", () => Mask()?.Invert == true, v => Set(m => m.Invert = v), "Invert the mask", "Hides everything outside"),
            Ui.Row(both), again, state, busy), new Thickness(10));
    }

    private async void Follow(TrackItem item, int index, int direction, FrameworkElement busy, ProgressBar progress)
    {
        if (_following is not null || Project.ClipOf(item) is not { Status: MediaStatus.Ready } clip || item.Effects.OfType<IdentityMaskEffect>().ElementAtOrDefault(index) is not { } mask)
            return;
        if (!item.Contains(_session.Programme.Position))
        {
            _session.Notify("Put the playhead where the mask is right.");
            return;
        }
        _session.Programme.Pause();
        int first = (int)Math.Floor(item.Start), last = (int)Math.Ceiling(item.SourceEnd), start = Math.Clamp((int)Math.Round(_session.SourceFrameOf(item)), first, last);
        var stop = _following = new CancellationTokenSource();
        (busy.Tag, progress.Value) = (true, 0);
        _rows.Refresh();
        try
        {
            var found = await MotionTracker.FollowAsync(clip.FilePath, clip.Info, mask.RegionAt(start), direction > 0 ? start : first, start, direction < 0 ? start : last, Fps, new Progress<double>(v => progress.Value = v), stop.Token);
            // The clip may have been changed or removed meanwhile.
            if (item.Effects.OfType<IdentityMaskEffect>().ElementAtOrDefault(index) is not { } now || Project.TrackOf(item) is null)
                return;
            now.Track = direction == 0 ? found.Samples : now.Track.Where(s => direction > 0 ? s.Frame < found.First : s.Frame > found.Last).Concat(found.Samples).OrderBy(s => s.Frame).ToList();
            _session.Commit("Track motion");
            bool isWhole = now.Track[0].Frame <= first + 2 && now.Track[^1].Frame >= last - 3;
            _session.Notify(isWhole ? "Mask tracked end to end. Watch it once." : "Tracking was lost part-way. Move the mask there and track again.", isWhole ? NoticeKind.Good : NoticeKind.Warning);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user.
        }
        catch (Exception ex) when (ex is System.IO.IOException or OpenCvSharp.OpenCVException or OpenCvSharp.OpenCvSharpException)
        {
            Log.Error("Motion tracking", ex);
            _session.Notify($"Tracking failed: {ex.Message}", NoticeKind.Error);
        }
        finally
        {
            _following = null;
            busy.Tag = false;
            _rows.Refresh();
        }
    }
}
