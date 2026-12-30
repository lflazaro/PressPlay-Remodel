using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using PressPlay.Common;
using PressPlay.Export;
using PressPlay.Media;

namespace PressPlay.Recording;

/// <summary>
/// Shows and records a camera with its microphone. A single ffmpeg does both things, so what is seen is what is
/// recorded and the sound can't drift from the lips. Its events arrive on another thread.
/// </summary>
public sealed class CameraRecorder : IDisposable
{
    public const int PreviewWidth = 960, PreviewHeight = 540, PreviewFps = 30;

    private sealed class Run(Process process, string file, double countdown)
    {
        public Process Process { get; } = process;

        /// <summary>Where it is being recorded, or empty if it is only being shown.</summary>
        public string File { get; } = file;
        public double Countdown { get; } = countdown;
        public StringBuilder Log { get; } = new();
        public Task Reading { get; set; } = Task.CompletedTask;
        public volatile bool IsClosing;
        public volatile int Pictures;
    }

    private readonly object _gate = new();
    private byte[] _latest = new byte[PreviewWidth * PreviewHeight * 4], _spare = new byte[PreviewWidth * PreviewHeight * 4];
    private bool _isNew;
    private double _peak = double.NegativeInfinity;
    private volatile Run? _run;

    /// <summary>A camera can only be opened once the one before has been let go.</summary>
    private readonly SemaphoreSlim _turn = new(1);

    /// <summary>There is another picture to show.</summary>
    public event Action? Advanced;

    /// <summary>The camera has stopped by itself. The argument is the reason, in plain words.</summary>
    public event Action<string>? Failed;

    public bool IsOpen => _run is not null;
    public bool HasPicture => _run is { Pictures: > 0 };

    /// <summary>Seconds recorded. Below zero while the countdown lasts; it comes from the pictures, so it's exact.</summary>
    public double? Seconds => _run is { File.Length: > 0 } run ? run.Pictures / (double)PreviewFps - run.Countdown : null;

    /// <summary>Only shows the camera.</summary>
    public Task OpenAsync(CaptureInput input) => StartAsync(input, "", 0, Array.Empty<string>());

    /// <summary>
    /// Records after a countdown, during which the camera is already open. The file is an .mkv, which can be read even
    /// if the computer turns off in the middle.
    /// </summary>
    public Task RecordAsync(CaptureInput input, string file, VideoEncoder encoder, CameraMode? mode, double countdown)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return StartAsync(input, file, countdown, FileArguments(input, file, encoder, mode, countdown));
    }

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    internal static List<string> FileArguments(CaptureInput input, string file, VideoEncoder encoder, CameraMode? mode, double countdown)
    {
        var (width, height, fps) = mode is null ? (1920, 1080, 30.0) : (mode.Width, mode.Height, Math.Clamp(mode.Fps, 10, 60));
        // Plenty of quality: this is an original.
        var delivery = new Delivery { Id = "camera", Name = "Camera", Codec = encoder.Codec, VideoMbps = 16, Container = "mkv" };
        var plan = EncoderArguments.Plan(delivery, width, height, fps, 0);
        var list = new List<string> { "-map", input.Video };
        if (input.Audio.Length > 0) list.AddRange(new[] { "-map", input.Audio });
        if (countdown > 0) list.AddRange(new[] { "-ss", N(countdown) });
        list.AddRange(new[] { "-vf", $"fps={N(fps)}:start_time=0,scale=trunc(iw/2)*2:trunc(ih/2)*2:out_color_matrix=bt709:out_range=tv,format={(encoder.IsHardware ? "nv12" : "yuv420p")}" });
        list.AddRange(EncoderArguments.Video(delivery, encoder, plan));
        // The camera doesn't wait. Two key frames per second make it quick to edit.
        if (encoder.Name == "libx264") list.AddRange(new[] { "-preset", "veryfast" });
        list.AddRange(new[] { "-g", N(Math.Max(1, Math.Round(fps / 2))) });
        if (input.Audio.Length > 0) list.AddRange(new[] { "-af", "aresample=async=1000:first_pts=0", "-c:a", "aac", "-b:a", "256k", "-ar", "48000" });
        list.AddRange(new[] { "-metadata", $"creation_time={DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}", "-f", "matroska", file });
        return list;
    }

    private async Task StartAsync(CaptureInput input, string file, double countdown, IReadOnlyList<string> recording)
    {
        await _turn.WaitAsync();
        try
        {
            await LetGoAsync();
            Start(input, file, countdown, recording);
        }
        finally
        {
            _turn.Release();
        }
    }

    private void Start(CaptureInput input, string file, double countdown, IReadOnlyList<string> recording)
    {
        var arguments = new List<string> { "-hide_banner", "-nostats", "-loglevel", "info", "-y" };
        arguments.AddRange(input.Arguments);
        arguments.AddRange(new[]
        {
            "-map", input.Video, "-an", "-vf",
            $"fps={PreviewFps}:start_time=0,scale={PreviewWidth}:{PreviewHeight}:force_original_aspect_ratio=decrease:flags=bilinear,pad={PreviewWidth}:{PreviewHeight}:(ow-iw)/2:(oh-ih)/2",
            "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"
        });
        if (input.Audio.Length > 0)
            arguments.AddRange(new[] { "-map", input.Audio, "-af", "aresample=48000,asetnsamples=1920,astats=metadata=1:reset=1:measure_perchannel=none:measure_overall=Peak_level,ametadata=mode=print:key=lavfi.astats.Overall.Peak_level", "-f", "null", "-" });
        arguments.AddRange(recording);

        var process = new Process { StartInfo = FFmpeg.StartInfo(FFmpeg.RequireFfmpeg(), arguments, redirectInput: true) };
        var run = new Run(process, file, countdown);
        process.ErrorDataReceived += (_, e) => Hear(run, e.Data);
        process.Start();
        ChildProcesses.Track(process);
        // A picture that arrives late is lost.
        FFmpeg.TrySetPriority(process, ProcessPriorityClass.AboveNormal);
        process.BeginErrorReadLine();
        lock (_gate) (_isNew, _peak) = (false, double.NegativeInfinity);
        _run = run;
        run.Reading = Task.Factory.StartNew(() => Read(run), TaskCreationOptions.LongRunning);
    }

    private void Hear(Run run, string? line)
    {
        if (line is null)
            return;
        const string Key = "Overall.Peak_level=";
        int at = line.IndexOf(Key, StringComparison.Ordinal);
        if (at < 0)
        {
            if (!line.Contains("pts_time:"))
                lock (run.Log)
                    if (run.Log.Length < 32 * 1024) run.Log.AppendLine(line);
            return;
        }
        if (run == _run && double.TryParse(line.AsSpan(at + Key.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out double level))
            lock (_gate) _peak = Math.Max(_peak, level);
    }

    /// <summary>Never stops reading, or ffmpeg would stop listening to the camera.</summary>
    private void Read(Run run)
    {
        var stream = run.Process.StandardOutput.BaseStream;
        try
        {
            while (true)
            {
                stream.ReadExactly(_spare);
                run.Pictures++;
                lock (_gate)
                {
                    (_latest, _spare) = (_spare, _latest);
                    _isNew = true;
                }
                Advanced?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The end, wanted or not.
        }
        run.Process.WaitForExit();
        if (run.IsClosing)
            return;
        string log;
        lock (run.Log) log = run.Log.ToString();
        Log.Warn($"Camera: {log}");
        Failed?.Invoke(Explain(log));
    }

    internal static string Explain(string log)
    {
        bool Says(params string[] words) => words.Any(w => log.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Says("already in use", "Could not run graph", "Device or resource busy") ? "The camera is in use, or blocked in Windows privacy settings."
            : Says("Could not find video device", "Could not find audio only device", "Could not enumerate") ? "It isn't connected any more."
            : Says("Could not set video options") ? "The camera doesn't support that size."
            : Says("No space left") ? "The disk is full."
            : FFmpeg.Explain(log);
    }

    /// <summary>Copies the newest picture, if it hasn't been taken yet.</summary>
    public bool TakePicture(Action<byte[]> use)
    {
        lock (_gate)
        {
            if (!_isNew)
                return false;
            _isNew = false;
            use(_latest);
            return true;
        }
    }

    /// <summary>Highest level of the microphone since the last time it was asked, 0 to 1.</summary>
    public float TakePeak()
    {
        lock (_gate)
        {
            double level = _peak;
            _peak = double.NegativeInfinity;
            return double.IsNegativeInfinity(level) ? 0 : (float)Math.Pow(10, level / 20);
        }
    }

    /// <summary>Closes the camera. Returns the file that was being recorded, or null if there wasn't any or it was too soon.</summary>
    public async Task<string?> CloseAsync()
    {
        await _turn.WaitAsync();
        try
        {
            return await LetGoAsync();
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task<string?> LetGoAsync()
    {
        if (_run is not { } run)
            return null;
        double seconds = Seconds ?? 0;
        run.IsClosing = true;
        _run = null;
        await Task.Run(async () =>
        {
            try
            {
                // The same key that stops it in a terminal: it closes the file properly.
                await run.Process.StandardInput.WriteAsync('q');
                await run.Process.StandardInput.FlushAsync();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // It has already ended.
            }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(run.File.Length > 0 ? 20 : 3));
            try
            {
                await run.Process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                FFmpeg.Kill(run.Process);
            }
            await run.Reading;
            run.Process.Dispose();
        });
        if (run.File.Length == 0)
            return null;
        if (seconds > 0.2)
            return await FinishAsync(run.File);
        Discard(run.File);
        return null;
    }

    /// <summary>Moves the recording to an .mp4, which every program opens, with the time it was made at. Nothing is encoded again.</summary>
    private static async Task<string?> FinishAsync(string file)
    {
        if (!File.Exists(file) || new FileInfo(file).Length < 2048)
        {
            Discard(file);
            return null;
        }
        var final = Path.ChangeExtension(file, ".mp4");
        var result = await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", file, "-map", "0", "-map_metadata", "0", "-c", "copy", "-movflags", "+faststart", final });
        if (result.Succeeded && File.Exists(final))
        {
            Discard(file);
            return final;
        }
        Log.Warn($"The recording stays as it is: {result.Errors}");
        Discard(final);
        return file;
    }

    private static void Discard(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Deleting {Path.GetFileName(file)}", ex);
        }
    }

    public void Dispose()
    {
        if (_run is not { } run)
            return;
        run.IsClosing = true;
        _run = null;
        FFmpeg.Kill(run.Process);
    }
}
