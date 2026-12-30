using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PressPlay.Audio;
using PressPlay.Commands;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Recording;
using PressPlay.Themes;

namespace PressPlay.Views.Panels;

/// <summary>Voice-over recorder and sound of the whole story.</summary>
public sealed class VoicePanel : PanelBase
{
    private readonly VoiceOver _voice;
    private readonly Button _record;
    private readonly TextBlock _hint = Remark("");
    private readonly LcdClock _clock = new() { Size = 18, Text = "0:00", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ComboBox _microphones = new();
    private readonly MicrophoneMeter _meter;
    private readonly System.Windows.Controls.Primitives.ToggleButton _test;
    private readonly ContentControl _script = new() { Focusable = false };
    private readonly StackPanel _mixer = new(), _takes = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private string _shownScript = "?", _shownMixer = "?", _shownTakes = "?";
    private bool _isListing, _isLevelling;

    public VoicePanel(EditorSession session, CommandSet commands, VoiceOver? voice = null) : base(session, commands, "Voice and sound")
    {
        _voice = voice ?? new VoiceOver(session);
        _meter = new MicrophoneMeter { Height = 14 };
        _record = Ui.Button("Record", ToggleRecording, IconKind.Record, "Record", "Record from the playhead  (R)");
        (_record.MinWidth, _record.Height) = (124, 36);
        AutomationProperties.SetName(_microphones, "Microphone");
        _microphones.SelectionChanged += (_, _) =>
        {
            if (_isListing || _microphones.SelectedItem is not ComboBoxItem { Tag: string id })
                return;
            Session.Settings.Microphone = id;
            if (_voice.Recorder.IsOpen && _voice.Stage == VoiceStage.Idle)
            {
                _voice.Recorder.Close();
                _voice.Open();
            }
        };
        _microphones.DropDownOpened += (_, _) => ListMicrophones();
        _test = Ui.Toggle(IconKind.Audio, "Test the microphone", false, isOn =>
        {
            if (isOn) _voice.Open();
            else if (_voice.Stage == VoiceStage.Idle) _voice.Recorder.Close();
            ShowStage();
        }, "ToolToggle");

        var countdown = Ui.Choice(new[] { 0, 1, 2, 3, 5 }, Session.Settings.CountdownSeconds, n => n == 0 ? "At once" : $"Count {n}", n => Session.Settings.CountdownSeconds = n, "Countdown");
        countdown.Width = 92;
        Top(Ui.Columns("Auto,*,Auto", _record, new Plate { Kind = PlateKind.Screen, CornerRadius = new CornerRadius(4), Height = 34, Margin = new Thickness(8, 0, 8, 0), Child = _clock }, countdown.With(c => c.VerticalAlignment = VerticalAlignment.Center)),
            Ui.Columns("*,6,Auto", _microphones, null, _test),
            _meter,
            Ui.Check("Monitor the story", _voice.HearStory, isOn => _voice.HearStory = isOn, "Use headphones"),
            Ui.Check("Trim and level takes", _voice.TidiesUp, isOn => _voice.TidiesUp = isOn, "Cuts the silence at both ends"));

        AudioMix Mix() => Project.Mix;
        Scroll.Content = Ui.Column(0,
            Ui.Column(8, _script, _hint).Margin(12, 0, 12, 12),
            Section("Mix", true,
                Rows.Switch("Ducking", () => Mix().IsDuckingEnabled, v => Mix().IsDuckingEnabled = v, "Ducking", "Lowers music and clips under the voice"),
                Rows.Number(new NumberRow("Clips", () => Mix().DuckClipsDb, v => Mix().DuckClipsDb = v, -40, 0, -14) { Step = "Ducking of the clips", Suffix = " dB" }),
                Rows.Number(new NumberRow("Music", () => Mix().DuckMusicDb, v => Mix().DuckMusicDb = v, -40, 0, -18) { Step = "Ducking of the music", Suffix = " dB" }),
                Ui.Row(Ui.Button("Level all voices", LevelVoices, IconKind.Audio, tip: "Same loudness for voice-over and interviews"))),
            Section("Tracks", true, _mixer),
            Section("Takes", false, _takes));

        _voice.PropertyChanged += (_, _) => ShowStage();
        _voice.Placed += item => Next(item);
        _timer.Tick += (_, _) => _meter.Show(_voice.Recorder.IsOpen ? _voice.Recorder.TakePeak() : 0);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                ListMicrophones();
                _timer.Start();
                return;
            }
            _timer.Stop();
            // Nobody wants a microphone open without knowing it.
            if (_voice.Stage == VoiceStage.Idle) _voice.Recorder.Close();
            _test.IsChecked = false;
        };
        ShowStage();
    }

    private void ListMicrophones()
    {
        var found = VoiceRecorder.Microphones();
        _isListing = true;
        _microphones.Items.Clear();
        if (found.Count == 0)
            _microphones.Items.Add(new ComboBoxItem { Content = "No microphone", Tag = "" });
        else
            _microphones.Items.Add(new ComboBoxItem { Content = $"Default ({found[0].Name})", Tag = "" });
        foreach (var microphone in found)
            _microphones.Items.Add(new ComboBoxItem { Content = microphone.Name, Tag = microphone.Id });
        _microphones.SelectedItem = _microphones.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == Session.Settings.Microphone) ?? _microphones.Items[0];
        _isListing = false;
    }

    // ── Recording ───────────────────────────────────────────────────────────

    public bool IsRecording => _voice.Stage is VoiceStage.Counting or VoiceStage.Recording;

    /// <summary>Starts recording at the playhead or, if it was recording, finishes.</summary>
    public void ToggleRecording()
    {
        if (_voice.Stage == VoiceStage.Idle)
        {
            var part = Session.CurrentPart;
            _ = _voice.StartAsync(part is { IsRead: true } ? part : null);
        }
        else
            _ = _voice.StopAsync();
    }

    /// <summary>Throws away what is being recorded.</summary>
    public bool CancelRecording()
    {
        if (!IsRecording)
            return false;
        _voice.Cancel();
        return true;
    }

    private void ShowStage()
    {
        bool isOn = IsRecording;
        _record.Content = isOn ? "Stop" : "Record";
        Look.SetIcon(_record, isOn ? IconKind.Stop : IconKind.Record);
        _record.IsEnabled = _voice.Stage != VoiceStage.Saving;
        _clock.Text = isOn ? _voice.Display : "0:00";
        _clock.Ink = _voice.Stage == VoiceStage.Recording ? Palette.Bad : Palette.Display;
        _microphones.IsEnabled = !isOn;
        if (!isOn) _test.IsChecked = _voice.Recorder.IsOpen;
        _hint.Text = _voice.Stage switch
        {
            VoiceStage.Counting => "Esc cancels",
            VoiceStage.Recording => "R: stop · Esc: discard",
            VoiceStage.Saving => "Placing…",
            _ => ""
        };
        _hint.Visibility = _hint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Next(TrackItemBase item)
    {
        int from = item.Position;
        var part = Session.CurrentPart;
        Session.Notify($"{TimeCode.FormatShort(FrameRates.ToSeconds(item.Length, Fps))} recorded.", NoticeKind.Good, "Retake", () =>
        {
            Session.UndoStep();
            Session.Programme.Seek(from);
            Session.CurrentPart = part;
            ToggleRecording();
        });
        // Ready for the next text that is still to be read.
        if (part is not null)
            Session.CurrentPart = Project.Rundown.SkipWhile(p => p != part).Skip(1).FirstOrDefault(IsToRead) ?? part;
        Invalidate();
    }

    private static bool IsToRead(RundownSegment part) => !part.IsFloated && part.Kind is SegmentKind.VoiceOver or SegmentKind.Closing or SegmentKind.StandUp && part.Status == SegmentStatus.ToDo;

    protected override void Update()
    {
        Rows.Refresh();
        ShowScript();
        ShowMixer();
        ShowTakes();
    }

    private void ShowScript()
    {
        var part = Session.CurrentPart ??= Project.Rundown.FirstOrDefault(IsToRead) ?? Project.Rundown.FirstOrDefault(p => p.Script.Trim().Length > 0);
        // On the heading of a block, what comes first in it.
        if (part is { IsBlock: true }) part = Project.Rundown.SkipWhile(p => p != part).FirstOrDefault(p => p.IsRead);
        var key = part is null ? "" : $"{part.Id}{part.Title}{part.Script}{part.Status}{Project.Rundown.Count}";
        if (key == _shownScript)
            return;
        _shownScript = key;
        if (part is null)
        {
            _script.Content = Remark("The outline's script shows here");
            return;
        }
        var readable = Project.Rundown.Where(p => p.IsRead).ToList();
        void Go(int by)
        {
            int at = readable.IndexOf(part) + by;
            if (at < 0 || at >= readable.Count)
                return;
            Session.CurrentPart = readable[at];
            UpdateNow();
        }
        var title = Ui.Text(part.Title.Length > 0 ? part.Title : RundownNames.NameOf(part.Kind), "Subtitle");
        title.VerticalAlignment = VerticalAlignment.Center;
        var words = Ui.Text(part.Script.Length > 0 ? part.Script : "No script yet", wraps: true, brush: part.Script.Length > 0 ? Palette.Text : Palette.TextFaint);
        (words.FontSize, words.LineHeight) = (17, 25);
        _script.Content = Ui.Column(8, Ui.Columns("Auto,*,Auto,Auto", Ui.Icon(part.Status == SegmentStatus.ToDo ? RundownNames.IconOf(part.Kind) : IconKind.Done, 17, part.Status == SegmentStatus.ToDo ? Palette.Of(part.Kind) : Palette.Good, new Thickness(0, 0, 8, 0)), title,
                Ui.Button(null, () => Go(-1), IconKind.ChevronLeft, "SmallTool", "Previous"), Ui.Button(null, () => Go(1), IconKind.ChevronRight, "SmallTool", "Next")),
            words, part.Script.Length > 0 ? Remark($"{part.WordCount} words, {TimeCode.FormatShort(part.ReadingSeconds(Project.Story.WordsPerMinute))}") : Ui.Row(Command("show-outline", "Write it")));
    }

    // ── Mixer ───────────────────────────────────────────────────────────────

    private PropertyRows? _mixerRows;

    private void ShowMixer()
    {
        var tracks = Project.Tracks.Where(t => t.Type != TimelineTrackType.Caption && t.Role != TrackRole.Graphics).ToList();
        var key = string.Join("|", tracks.Select(t => t.GetHashCode()));
        if (key == _shownMixer)
        {
            _mixerRows?.Refresh();
            return;
        }
        _shownMixer = key;
        _mixerRows = new PropertyRows(Session);
        _mixer.Children.Clear();
        foreach (var track in tracks)
        {
            var mute = Ui.Toggle(IconKind.Speaker, "Mute", track.IsMuted, isOn =>
            {
                track.IsMuted = isOn;
                Session.Commit(isOn ? "Mute track" : "Unmute track");
            });
            Look.SetCheckedIcon(mute, IconKind.SpeakerMuted);
            _mixerRows.Follow(() => mute.IsChecked = track.IsMuted);
            _mixer.Children.Add(Ui.Columns("*,4,Auto", _mixerRows.Number(new NumberRow(track.Name, () => track.Volume, v => track.Volume = v, 0, 4, 1) { Step = "Volume of the track", IsLogarithmic = true, Format = Decibels.Format, Parse = Decibels.Parse }), null, mute).Margin(0, 0, 0, 4));
        }
        _mixer.Children.Add(_mixerRows.Number(new NumberRow("Everything", () => Project.Mix.MasterVolume, v => Project.Mix.MasterVolume = v, 0, 4, 1) { Step = "Volume of the story", IsLogarithmic = true, Format = Decibels.Format, Parse = Decibels.Parse }).Margin(0, 4, 24, 0));
    }

    private async void LevelVoices()
    {
        if (_isLevelling)
            return;
        var voices = Project.Tracks.Where(t => t.Role is TrackRole.Voice or TrackRole.Sync).SelectMany(t => t.Items).OfType<MediaTrackItem>()
            .Concat(Project.Tracks.Where(t => t is { Role: TrackRole.Picture, IsVideo: true }).SelectMany(t => t.Items).OfType<MediaTrackItem>().Where(i => Project.ClipOf(i)?.Speaker.Length > 0))
            .Where(i => i is { IsEnabled: true, IsMuted: false } && Project.ClipOf(i) is { IsOffline: false, Info.HasAudio: true }).ToList();
        if (voices.Count == 0)
        {
            Session.Notify("No voices found.");
            return;
        }
        _isLevelling = true;
        try
        {
            int count = await ClipLoudness.MatchAsync(voices, i => Project.ClipOf(i)!, Session.Sound, Fps);
            Session.CommitEdit("Level voices");
            Session.Notify(count == 1 ? "1 voice levelled." : $"{count} voices levelled.", NoticeKind.Good);
        }
        finally
        {
            _isLevelling = false;
        }
    }

    // ── Recordings ──────────────────────────────────────────────────────────

    private void ShowTakes()
    {
        var folder = AppPaths.RecordingsFor(Session.FilePath, create: false);
        var takes = Project.Clips.Where(c => c.Info is { HasAudio: true, HasVideo: false } && (c.Notes == "Voice-over" || c.FilePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase))).Reverse().ToList();
        var key = string.Join("|", takes.Select(t => t.Id + t.UseCount + t.DisplayName));
        if (key == _shownTakes)
            return;
        _shownTakes = key;
        _takes.Children.Clear();
        if (takes.Count == 0)
            _takes.Children.Add(Remark("No takes yet"));
        foreach (var clip in takes)
        {
            var name = Ui.Text(clip.DisplayName, brush: clip.UseCount > 0 ? Palette.Text : Palette.TextSoft);
            var detail = Ui.Text(clip.DurationLabel + (clip.UseCount > 0 ? ", used" : ""), "Small");
            _takes.Children.Add(Ui.Columns("Auto,*,Auto", Ui.Button(null, () => Session.OpenSource(clip), IconKind.Play, "SmallTool", "Listen").Margin(0, 0, 6, 0), Ui.Column(0, name, detail), Ui.Button("Place", () => Use(clip), tip: "At the playhead")).Margin(0, 0, 0, 6));
        }
    }

    private void Use(ProjectClip clip)
    {
        var item = Session.Editor.Create(clip);
        Session.Editor.Overwrite(Session.Editor.TrackFor(item, TrackRole.Voice), Session.Programme.Position, item);
        Session.CommitEdit("Voice-over");
        Session.Select(item);
    }
}

/// <summary>Level of the microphone: green is right, amber is loud, red crackles.</summary>
public sealed class MicrophoneMeter : FrameworkElement
{
    private const double Floor = -60;
    private double _level = Floor, _held = Floor;
    private int _holding;

    /// <param name="peak">Highest sample since the last time, 0 to 1.</param>
    public void Show(float peak)
    {
        double level = peak <= 0 ? Floor : Math.Max(Floor, 20 * Math.Log10(peak));
        double shown = Math.Max(level, _level - 2.2);
        if (level >= _held || --_holding < 0) (_held, _holding) = (level, 28);
        if (Math.Abs(shown - _level) < 0.05 && shown <= Floor && _held <= Floor)
            return;
        _level = shown;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext c)
    {
        const double pitch = 5;
        Bevel.Hollow(c, new Rect(RenderSize), new CornerRadius(3), Bevel.Glass, Bevel.Pixel(this), 4);
        int count = Math.Max(1, (int)((ActualWidth - 7) / pitch));
        for (int i = 0; i < count; i++)
        {
            double db = Floor * (1 - (i + 0.5) / count);
            bool isLit = _level > db || _held > Floor && Math.Abs(_held - db) <= -Floor / count / 2;
            var (on, off) = db < -12 ? (LevelMeter.Green, LevelMeter.GreenOff) : db < -4 ? (LevelMeter.Yellow, LevelMeter.YellowOff) : (LevelMeter.Red, LevelMeter.RedOff);
            c.DrawRectangle(isLit ? on : off, null, new Rect(4 + i * pitch, 4, pitch - 1, Math.Max(1, ActualHeight - 9)));
        }
    }
}
