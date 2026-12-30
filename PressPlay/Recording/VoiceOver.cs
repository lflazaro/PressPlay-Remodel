using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Editing;
using PressPlay.Models;

namespace PressPlay.Recording;

public enum VoiceStage { Idle, Counting, Recording, Saving }

/// <summary>
/// Records the voice-over straight onto the timeline: counts down, plays the story while the reporter speaks and
/// puts what was said where it was said.
/// </summary>
public sealed partial class VoiceOver : ObservableObject, IDisposable
{
    private readonly EditorSession _session;
    private readonly List<double> _offsets = new();
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private CancellationTokenSource? _counting;
    private RundownSegment? _part;
    private int _from;
    private bool _isPlayingAlong;

    [ObservableProperty]
    private VoiceStage _stage;

    /// <summary>What to show in large: the countdown or the time recorded.</summary>
    [ObservableProperty]
    private string _display = "";

    /// <summary>The story sounds while recording. Only with headphones.</summary>
    public bool HearStory { get; set; }

    /// <summary>Takes out the silence at both ends and brings the voice to its usual level.</summary>
    public bool TidiesUp { get; set; } = true;

    public VoiceRecorder Recorder { get; }

    /// <summary>A voice has been recorded and placed.</summary>
    public event Action<TrackItemBase>? Placed;

    public VoiceOver(EditorSession session, VoiceRecorder? recorder = null)
    {
        _session = session;
        Recorder = recorder ?? new VoiceRecorder();
        Recorder.Advanced += seconds =>
        {
            // On the thread of the driver, so as to compare both clocks at the same instant.
            if (_isPlayingAlong && seconds is > 0.35 and < 8 && _session.Programme.HeardFrame is { } heard)
                lock (_offsets)
                    _offsets.Add(FrameRates.ToSeconds(heard, _session.Project.Fps) - seconds);
            _ui?.Post(_ => { if (Stage == VoiceStage.Recording) Display = TimeCode.FormatShort(seconds); }, null);
        };
        Recorder.Failed += message => _ui?.Post(_ =>
        {
            if (Stage is VoiceStage.Idle or VoiceStage.Saving)
                return;
            _session.Notify($"The microphone has stopped: {message}", NoticeKind.Error);
            _ = StopAsync();
        }, null);
        session.Programme.PropertyChanged += (_, e) =>
        {
            // Pausing the story ends the recording; reaching its end doesn't.
            if (e.PropertyName == nameof(session.Programme.IsPlaying) && !session.Programme.IsPlaying && Stage == VoiceStage.Recording && _isPlayingAlong && session.Programme.Position < session.Project.DurationFrames - 2)
                _ = StopAsync();
        };
    }

    partial void OnStageChanged(VoiceStage value) => _session.OnAir = Banner;
    partial void OnDisplayChanged(string value) => _session.OnAir = Banner;

    private string? Banner => Stage switch { VoiceStage.Counting => Display, VoiceStage.Recording => $"REC {Display}", _ => null };

    /// <summary>Counts down and starts recording at the playhead.</summary>
    /// <param name="part">Part of the rundown being read, if it is one.</param>
    public async Task StartAsync(RundownSegment? part)
    {
        if (Stage != VoiceStage.Idle)
            return;
        var programme = _session.Programme;
        programme.Pause();
        _session.FinishTyping();
        (_part, _from) = (part, programme.Position);
        if (!Open())
            return;

        var counting = _counting = new CancellationTokenSource();
        Stage = VoiceStage.Counting;
        try
        {
            for (int n = Math.Clamp(_session.Settings.CountdownSeconds, 0, 10); n > 0; n--)
            {
                Display = n.ToString();
                await Task.Delay(1000, counting.Token);
            }
        }
        catch (OperationCanceledException)
        {
            Stage = VoiceStage.Idle;
            Recorder.Close();
            return;
        }

        lock (_offsets) _offsets.Clear();
        try
        {
            Recorder.Start(NewFile());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Error("Recording the voice", ex);
            _session.Notify($"Recording not saved: {ex.Message}", NoticeKind.Error);
            Stage = VoiceStage.Idle;
            Recorder.Close();
            return;
        }
        Display = "0:00";
        _isPlayingAlong = _from < _session.Project.DurationFrames - 2;
        Stage = VoiceStage.Recording;
        if (!_isPlayingAlong)
            return;
        // Without headphones the microphone would record the story again.
        programme.MonitorVolume = HearStory ? _session.Settings.MonitorVolume : 0;
        programme.Play(1);
    }

    /// <summary>Opens the chosen microphone, to see its level or to record.</summary>
    public bool Open()
    {
        if (Recorder.IsOpen)
            return true;
        try
        {
            Recorder.Open(_session.Settings.Microphone);
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or NAudio.MmException or ArgumentException)
        {
            Log.Warn("Opening the microphone", ex);
            // Usual when the one that was chosen has been unplugged.
            if (_session.Settings.Microphone.Length > 0)
            {
                _session.Settings.Microphone = "";
                return Open();
            }
            _session.Notify(ex is UnauthorizedAccessException ? "Microphone blocked in Windows privacy settings." : "No microphone found.", NoticeKind.Error);
            return false;
        }
    }

    private string NewFile()
    {
        var folder = AppPaths.RecordingsFor(_session.FilePath);
        var name = _part is { Title.Length: > 0 } ? string.Concat(_part.Title.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim(' ', '.') : "Voice-over";
        for (int n = 1; ; n++)
        {
            var file = Path.Combine(folder, n == 1 ? $"{name}.wav" : $"{name} {n}.wav");
            if (!File.Exists(file))
                return file;
        }
    }

    /// <summary>Leaves the countdown, or throws away what is being recorded.</summary>
    public void Cancel()
    {
        if (Stage == VoiceStage.Counting)
            _counting?.Cancel();
        else if (Stage == VoiceStage.Recording)
        {
            Stage = VoiceStage.Saving;
            Leave();
            if (Recorder.Finish() is { } voice)
                Delete(voice.File);
            Recorder.Close();
            _session.Programme.Seek(_from);
            Stage = VoiceStage.Idle;
        }
    }

    private void Leave()
    {
        _session.Programme.Pause();
        _session.Programme.MonitorVolume = _session.Settings.MonitorVolume;
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Discarded recording", ex);
        }
    }

    /// <summary>Ends the recording and puts it on the timeline.</summary>
    public async Task StopAsync()
    {
        if (Stage == VoiceStage.Counting)
        {
            _counting?.Cancel();
            return;
        }
        if (Stage != VoiceStage.Recording)
            return;
        Stage = VoiceStage.Saving;
        Leave();
        var voice = Recorder.Finish();
        Recorder.Close();
        try
        {
            if (voice is null || voice.Seconds < 0.4)
            {
                if (voice is not null) Delete(voice.File);
                return;
            }
            if (voice.IsSilent)
            {
                Delete(voice.File);
                _session.Notify("Silent recording. Check the microphone.", NoticeKind.Warning);
                return;
            }
            await PlaceAsync(voice);
        }
        finally
        {
            Stage = VoiceStage.Idle;
        }
    }

    private async Task PlaceAsync(RecordedVoice voice)
    {
        var project = _session.Project;
        var clip = _session.Library.Add(new[] { voice.File }).FirstOrDefault();
        if (clip is null)
            return;
        clip.Rights = RightsStatus.Own;
        clip.Notes = "Voice-over";
        if (project.Story.Reporter.Length > 0) (clip.Speaker, clip.SpeakerRole) = (project.Story.Reporter, "Reporter");
        bool isReady = await _session.Library.WhenReadyAsync(clip);
        if (!isReady || project != _session.Project)
        {
            if (!isReady) _session.Notify($"Recording can't be read: {voice.File}", NoticeKind.Error);
            return;
        }

        double start = TidiesUp ? voice.VoiceStart : 0, end = TidiesUp ? voice.VoiceEnd : voice.Seconds, at = FrameRates.ToSeconds(_from, project.Fps);
        double? offset = Offset();
        if (offset is { } first)
        {
            // Spoken to the picture: each word stays where it was said.
            if (first + start < at) start = at - first;
            at = first + start;
        }
        var item = _session.Editor.Create(clip, start, end);
        item.Channels = voice.Channels;
        (item.FadeInFrame, item.FadeOutFrame) = (1, 1);
        var track = _session.Editor.TrackFor(item, TrackRole.Voice);
        int position = Math.Max(0, FrameRates.ToFrames(at, project.Fps));
        _session.Editor.Overwrite(track, position, item);
        if (TidiesUp)
            await ClipLoudness.MatchAsync(new[] { item }, i => project.ClipOf(i)!, _session.Sound, project.Fps);

        var part = _part is not null && project.Rundown.Contains(_part) ? _part : null;
        if (part is not null)
        {
            (part.StartFrame, part.EndFrame) = (item.Position, item.EndPosition);
            if (part.Status == SegmentStatus.ToDo) part.Status = SegmentStatus.Recorded;
        }
        _session.CommitEdit("Voice-over");
        _session.Programme.Seek(item.EndPosition);
        if (voice.IsClipped)
            _session.Notify("The recording clips. Lower the microphone and repeat.", NoticeKind.Warning);
        Placed?.Invoke(item);
    }

    /// <summary>Second of the story that was being heard when the recording began.</summary>
    private double? Offset()
    {
        lock (_offsets)
        {
            if (!_isPlayingAlong || _offsets.Count == 0)
                return null;
            var sorted = _offsets.Order().ToList();
            return sorted[sorted.Count / 2];
        }
    }

    public void Dispose()
    {
        _counting?.Cancel();
        Recorder.Dispose();
    }
}
