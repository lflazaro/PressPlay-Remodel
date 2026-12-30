using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Models;
using PressPlay.Rendering;
using RenderOptions = PressPlay.Rendering.RenderOptions;

namespace PressPlay.Playback;

public enum PreviewQuality
{
    /// <summary>Lowers the resolution only while the computer can't keep up.</summary>
    Automatic,
    Full,
    Half,
    Quarter
}

/// <summary>
/// Shows and plays a timeline. The interface talks to it from its own thread and never waits: decoding,
/// compositing and mixing happen elsewhere and finished pictures come back through <see cref="FrameReady"/>.
/// </summary>
public sealed partial class PlaybackEngine : ObservableObject, IDisposable
{
    private const int QueueLength = 6;

    private sealed record ReadyFrame(int RunId, double Due, int Frame, PixelBuffer Picture);
    private sealed record ComposeJob(int RunId, double Due, PreparedFrame Prepared);

    private readonly FrameSource _frames;
    private readonly PcmStore _sound;
    private readonly Compositor _compositor;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly object _gate = new();
    private readonly Thread _decoder, _painter;
    private readonly BlockingCollection<ComposeJob> _toCompose = new(2);
    private readonly Queue<ReadyFrame> _ready = new();

    private volatile RenderTimeline? _timeline;
    private volatile AudioMixer? _mixer;
    private volatile PlaybackRun? _run;
    private AudioOutput? _output;
    private ScrubSound? _scrub;
    private int? _wanted;
    private int _inFlight;
    private int _viewWidth = 640, _viewHeight = 360;
    private double _reduction = 1;
    private int _late, _onTime;
    private bool _mixerPending, _mixerRunning;
    private bool _closing;

    [ObservableProperty]
    private int _position;

    [ObservableProperty]
    private bool _isPlaying;

    /// <summary>1 = normal speed. Negative plays backwards.</summary>
    [ObservableProperty]
    private double _rate = 1;

    [ObservableProperty]
    private bool _isLooping;

    [ObservableProperty]
    private PreviewQuality _quality;

    /// <summary>Volume of the speakers. The programme isn't affected.</summary>
    [ObservableProperty]
    private double _monitorVolume = 1;

    /// <summary>Pictures skipped since playback started because they weren't ready in time.</summary>
    [ObservableProperty]
    private int _droppedFrames;

    /// <summary>Loop limits in frames. Without them the whole programme repeats.</summary>
    public int? LoopStart { get; set; }
    public int? LoopEnd { get; set; }

    /// <summary>Use the lighter copies while playing and scrubbing.</summary>
    public bool UseProxies { get; set; } = true;

    /// <summary>Lets the words be heard while the playhead is dragged.</summary>
    public bool ScrubWithSound { get; set; } = true;

    /// <summary>A picture to show, on the interface thread. The handler copies it; it is released afterwards.</summary>
    public event Action<PixelBuffer, int>? FrameReady;

    /// <summary>Playback reached the end by itself.</summary>
    public event Action? Finished;

    public RenderTimeline? Timeline => _timeline;
    public AudioMixer? Mixer => _mixer;

    /// <summary>Where a graphic is before it is moved or scaled, in project pixels.</summary>
    public SkiaSharp.SKRect BoundsOf(GraphicTrackItem item, Project project) => _compositor.BoundsOf(item, project);

    public PlaybackEngine(FrameSource frames, PcmStore sound)
    {
        _frames = frames;
        _sound = sound;
        _compositor = new Compositor(frames);
        _sound.Ready += OnSoundReady;
        _decoder = new Thread(DecodeLoop) { IsBackground = true, Name = "Preview decoder" };
        _painter = new Thread(ComposeLoop) { IsBackground = true, Name = "Preview compositor" };
        _decoder.Start();
        _painter.Start();
    }

    // ── What to show ────────────────────────────────────────────────────────

    /// <summary>A new version of the programme, after an edit or when another project is opened.</summary>
    public void SetTimeline(RenderTimeline timeline)
    {
        _timeline = timeline;
        BuildMixer();
        if (Position > timeline.Duration)
            Position = timeline.Duration;
        if (!IsPlaying)
            Request(Position);
    }

    /// <summary>Size of the viewer in physical pixels.</summary>
    public void SetViewSize(int width, int height)
    {
        width = Math.Max(16, width);
        height = Math.Max(16, height);
        if (width == _viewWidth && height == _viewHeight)
            return;
        (_viewWidth, _viewHeight) = (width, height);
        if (!IsPlaying)
            Request(Position);
    }

    public void Refresh()
    {
        if (!IsPlaying)
            Request(Position);
    }

    private RenderOptions OptionsFor(RenderTimeline timeline, bool playing, bool useProxies)
    {
        double reduction = !playing ? 1 : Quality switch
        {
            PreviewQuality.Half => 0.5,
            PreviewQuality.Quarter => 0.25,
            PreviewQuality.Automatic => _reduction,
            _ => 1
        };
        double scale = Math.Min(1, Math.Min((double)_viewWidth / timeline.Width, (double)_viewHeight / timeline.Height)) * reduction;
        int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
        return new RenderOptions { Width = Even(timeline.Width * scale), Height = Even(timeline.Height * scale), UseProxies = useProxies };
    }

    private void Request(int frame)
    {
        lock (_gate)
        {
            _wanted = frame;
            Monitor.PulseAll(_gate);
        }
    }

    // ── Transport ───────────────────────────────────────────────────────────

    public void Seek(int frame, bool scrub = false)
    {
        frame = Math.Clamp(frame, 0, Math.Max(0, _timeline?.Duration ?? 0));
        bool wasPlaying = IsPlaying;
        if (wasPlaying && !scrub)
        {
            Position = frame;
            Begin(frame, Rate);
            return;
        }
        if (wasPlaying)
            Pause();

        bool moved = Position != frame;
        Position = frame;
        Request(frame);
        if (scrub && moved && ScrubWithSound && _timeline is { } timeline && _mixer is { } mixer)
            (_scrub ??= new ScrubSound(() => MonitorVolume)).Play(mixer, (long)(frame * timeline.SecondsPerFrame * AudioMixer.SampleRate));
    }

    public void Play(double rate = 1)
    {
        if (_timeline is not { Duration: > 0 } timeline || rate == 0)
            return;
        int start = Position;
        if (rate > 0 && start >= timeline.Duration - 1 && !IsLooping)
            start = 0;
        if (rate < 0 && start <= 0)
            return;
        if (IsLooping && rate > 0 && LoopStart is { } a && LoopEnd is { } b && b > a && (start < a || start >= b))
            start = a;
        Begin(start, rate);
    }

    public void TogglePlay()
    {
        if (IsPlaying) Pause();
        else Play();
    }

    /// <summary>J and L: each press goes faster in its direction; pressing the other one slows down first.</summary>
    public void Shuttle(int direction)
    {
        double[] speeds = { 1, 1.5, 2, 4, 8 };
        double current = IsPlaying ? Rate : 0;
        if (current == 0 || Math.Sign(current) != direction)
        {
            if (Math.Abs(current) > 1)
            {
                int down = Array.FindLastIndex(speeds, s => s < Math.Abs(current) - 0.01);
                Play(Math.Sign(current) * speeds[Math.Max(0, down)]);
                return;
            }
            Play(direction);
            return;
        }
        int next = Array.FindIndex(speeds, s => s > Math.Abs(current) + 0.01);
        Play(direction * (next < 0 ? speeds[^1] : speeds[next]));
    }

    public void Pause()
    {
        if (!IsPlaying)
            return;
        EndRun();
        IsPlaying = false;
        Rate = 1;
        _reduction = 1;
        Request(Position);
    }

    private void Begin(int start, double rate)
    {
        if (_timeline is not { } timeline)
            return;
        EndRun();
        _scrub?.Silence();
        double end = LoopEnd is { } e && LoopStart is { } s && e > s ? e : timeline.Duration, from = LoopEnd > LoopStart ? LoopStart!.Value : 0;
        var run = new PlaybackRun(start, rate, FrameRates.Exact(timeline.Fps), IsLooping ? from : null, IsLooping ? end : null);
        DroppedFrames = 0;
        (_late, _onTime) = (0, 0);
        Rate = rate;
        _started = Stopwatch.StartNew();
        lock (_gate)
        {
            _wanted = null;
            _run = run;
            Monitor.PulseAll(_gate);
        }
        if (!IsPlaying)
            IsPlaying = true;
        if (_ui is not null)
        {
            CompositionTarget.Rendering -= OnRendering;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    private Stopwatch _started = new();

    private void EndRun()
    {
        CompositionTarget.Rendering -= OnRendering;
        lock (_gate)
        {
            _run = null;
            while (_ready.TryDequeue(out var frame))
                frame.Picture.Dispose();
            Monitor.PulseAll(_gate);
        }
        _output?.Dispose();
        _output = null;
    }

    /// <summary>The timeline frame coming out of the speakers right now, for whoever records along with it.</summary>
    public double? HeardFrame => _run is { } run && _output is { } output ? run.FrameAt(output.Heard) : null;

    public AudioLevels Levels => _output?.Levels ?? AudioLevels.Silence;

    private void OnRendering(object? sender, EventArgs e) => Tick();

    /// <summary>Shows whatever is due. Called for every refresh of the screen while playing.</summary>
    public void Tick()
    {
        if (_run is not { } run || _timeline is not { } timeline)
            return;

        if (_output is null)
        {
            // The sound waits for the first pictures, but not for ever.
            int ready;
            lock (_gate)
                ready = _ready.Count;
            if (ready < 2 && _started.ElapsedMilliseconds < 600)
                return;
            _output = new AudioOutput(run, () => _mixer, MonitorVolume);
            _output.Start();
        }

        double heard = _output.Heard;
        ReadyFrame? show = null;
        lock (_gate)
        {
            while (_ready.Count > 0 && _ready.Peek().Due <= heard + 0.006)
            {
                show?.Picture.Dispose();
                show = _ready.Dequeue();
            }
            Monitor.PulseAll(_gate);
        }

        double exact = run.FrameAt(heard);
        if (!run.IsLooping && (exact >= timeline.Duration || (run.Rate < 0 && exact <= 0)))
        {
            show?.Picture.Dispose();
            Position = run.Rate > 0 ? timeline.Duration : 0;
            Pause();
            Finished?.Invoke();
            return;
        }

        Position = Math.Clamp((int)Math.Floor(exact + 1e-6), 0, timeline.Duration);
        if (show is not null)
        {
            FrameReady?.Invoke(show.Picture, show.Frame);
            show.Picture.Dispose();
        }
    }

    partial void OnMonitorVolumeChanged(double value)
    {
        if (_output is { } output)
            output.Volume = value;
    }

    partial void OnIsLoopingChanged(bool value)
    {
        if (IsPlaying)
            Begin(Position, Rate);
    }

    // ── Sound ───────────────────────────────────────────────────────────────

    private void OnSoundReady(string path) => BuildMixer();

    /// <summary>Rebuilds the mix in the background. Several requests in a row become one.</summary>
    private void BuildMixer()
    {
        lock (_gate)
        {
            _mixerPending = true;
            if (_mixerRunning || _closing)
                return;
            _mixerRunning = true;
        }
        Task.Run(() =>
        {
            while (true)
            {
                lock (_gate)
                {
                    if (!_mixerPending || _closing)
                    {
                        _mixerRunning = false;
                        return;
                    }
                    _mixerPending = false;
                }
                try
                {
                    if (_timeline is { } timeline)
                    {
                        _mixer = new AudioMixer(timeline, _sound.TryGet);
                        MixChanged?.Invoke();
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Building the mix", ex);
                }
            }
        });
    }

    /// <summary>The mix has been rebuilt. Raised on a background thread.</summary>
    public event Action? MixChanged;

    // ── Pictures ────────────────────────────────────────────────────────────

    private void DecodeLoop()
    {
        while (true)
        {
            int? single = null;
            PlaybackRun? run;
            lock (_gate)
            {
                while (!_closing && _wanted is null && _run is null)
                    Monitor.Wait(_gate);
                if (_closing)
                    return;
                run = _run;
                if (run is null)
                    (single, _wanted) = (_wanted, null);
            }

            try
            {
                if (run is not null)
                    DecodeRun(run);
                else if (single is { } frame)
                    ShowSingle(frame);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Error("Preview", ex);
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>A still frame: first with whatever is quickest, then properly once the playhead rests.</summary>
    private void ShowSingle(int frame)
    {
        if (_timeline is not { } timeline)
            return;
        bool hasProxies = UseProxies && timeline.Media.Values.Any(m => m.ProxyPath is not null);
        if (hasProxies)
        {
            Show(timeline, frame, OptionsFor(timeline, false, true));
            lock (_gate)
            {
                if (_wanted is null && _run is null && !_closing)
                    Monitor.Wait(_gate, 160);
                if (_wanted is not null || _run is not null || _closing)
                    return;
            }
        }
        Show(timeline, frame, OptionsFor(timeline, false, false));

        void Show(RenderTimeline t, int f, RenderOptions options)
        {
            // Past the end the last picture stays, so there is something to look at while adding the next clip.
            int shown = f >= t.Duration && t.Duration > 0 ? t.Duration - 1 : f;
            var picture = _compositor.Render(t, shown, options);
            Post(() =>
            {
                if (!IsPlaying)
                    FrameReady?.Invoke(picture, f);
                picture.Dispose();
            });
        }
    }

    private void Post(Action action)
    {
        if (_ui is null) action();
        else _ui.Post(_ => action(), null);
    }

    private void DecodeRun(PlaybackRun run)
    {
        double due = 0;
        int preroll = 0;
        while (true)
        {
            RenderTimeline? timeline;
            lock (_gate)
            {
                while (!_closing && _run == run && _ready.Count + _inFlight >= QueueLength)
                    Monitor.Wait(_gate, 100);
                if (_closing || _run != run)
                    return;
                timeline = _timeline;
            }
            if (timeline is null)
                return;

            // Running late: jump to what will be on air by the time it is ready.
            double heard = _output?.Heard ?? 0;
            if (due < heard - run.Interval * 0.5)
            {
                int skipped = (int)Math.Ceiling((heard + run.Interval * 1.5 - due) / run.Interval);
                due += skipped * run.Interval;
                Adapt(false);
                Post(() => DroppedFrames += skipped);
            }
            else
            {
                Adapt(true);
            }

            double exact = run.FrameAt(due + 1e-7);
            int frame = (int)Math.Floor(exact + 1e-6);
            if (!run.IsLooping && (frame >= timeline.Duration || frame < 0))
            {
                lock (_gate)
                    if (_run == run && !_closing)
                        Monitor.Wait(_gate, 50);
                if (_run != run)
                    return;
                continue;
            }

            var options = OptionsFor(timeline, true, UseProxies);
            if (run.Rate < 0)
                ReadBackwards(run, timeline, frame, options);

            var prepared = _compositor.Prepare(timeline, frame, options);
            Interlocked.Increment(ref _inFlight);
            _toCompose.Add(new ComposeJob(run.Id, due, prepared));
            due += run.Interval;

            if (run.Rate > 0 && ++preroll % 10 == 1)
                ThreadPool.UnsafeQueueUserWorkItem(_ =>
                {
                    try
                    {
                        if (_run == run)
                            _compositor.Preroll(timeline, frame, (int)(run.Fps * 1.2 * Math.Max(1, run.Rate)), options);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Preroll", ex);
                    }
                }, null);
        }
    }

    private int _cachedDownTo = int.MaxValue;
    private (int Run, int Width) _backwards;

    /// <summary>
    /// Files can only be read forwards at any speed. Going back, half a second is read in one go and
    /// then taken from memory in reverse.
    /// </summary>
    private void ReadBackwards(PlaybackRun run, RenderTimeline timeline, int frame, RenderOptions options)
    {
        if (_backwards != (run.Id, options.Width))
            (_backwards, _cachedDownTo) = ((run.Id, options.Width), int.MaxValue);
        if (frame >= _cachedDownTo && _cachedDownTo != int.MaxValue)
            return;
        int step = run.Step, count = Math.Max(4, (int)(run.Fps * 0.5 / step));
        int first = Math.Max(0, frame - (count - 1) * step);
        first += (frame - first) % step;
        for (int f = first; f < frame && _run == run; f += step)
            _compositor.Prepare(timeline, f, options).Dispose();
        _cachedDownTo = first;
    }

    /// <summary>Lowers the preview resolution when pictures arrive late, and tries again after a while.</summary>
    private void Adapt(bool inTime)
    {
        if (Quality != PreviewQuality.Automatic)
            return;
        if (inTime)
        {
            if (++_onTime > 750 && _reduction < 1)
                (_reduction, _onTime, _late) = (Math.Min(1, _reduction * 1.34), 0, 0);
            if (_onTime % 100 == 0 && _late > 0)
                _late--;
        }
        else
        {
            _onTime = 0;
            if (++_late >= 3 && _reduction > 0.34)
                (_reduction, _late) = (_reduction * 0.75, 0);
        }
    }

    private void ComposeLoop()
    {
        foreach (var job in _toCompose.GetConsumingEnumerable())
        {
            PixelBuffer? picture = null;
            try
            {
                if (_run?.Id == job.RunId)
                    picture = _compositor.Compose(job.Prepared);
            }
            catch (Exception ex)
            {
                Log.Error("Preview", ex);
            }
            finally
            {
                job.Prepared.Dispose();
            }

            lock (_gate)
            {
                Interlocked.Decrement(ref _inFlight);
                if (picture is not null && _run?.Id == job.RunId)
                {
                    _ready.Enqueue(new ReadyFrame(job.RunId, job.Due, job.Prepared.Frame, picture));
                    picture = null;
                }
                Monitor.PulseAll(_gate);
            }
            picture?.Dispose();
        }
    }

    public void Dispose()
    {
        EndRun();
        _sound.Ready -= OnSoundReady;
        lock (_gate)
        {
            _closing = true;
            Monitor.PulseAll(_gate);
        }
        _decoder.Join(3000);
        _toCompose.CompleteAdding();
        _painter.Join(3000);
        _scrub?.Dispose();
        _compositor.Dispose();
    }
}
