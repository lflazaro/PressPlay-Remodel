using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using PressPlay.Audio;
using PressPlay.Captions;
using PressPlay.Common;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Export;

/// <summary>One file to be written.</summary>
public sealed record ExportTarget(Delivery Delivery, string File);

public sealed record ExportRequest
{
    public required Project Project { get; init; }
    public required IReadOnlyList<ExportTarget> Targets { get; init; }

    /// <summary>First frame and first frame after the last one.</summary>
    public required int From { get; init; }
    public required int To { get; init; }

    /// <summary>"auto", "software" or the name of an ffmpeg encoder.</summary>
    public string Encoder { get; init; } = "auto";
}

public sealed record ExportProgress(double Fraction, string Stage, double FramesPerSecond, double Speed, TimeSpan? Remaining);

public sealed record ExportedFile(Delivery Delivery, string File, string? CaptionFile, long Bytes, VideoEncoder? Encoder, LoudnessResult? Loudness);

public sealed record ExportResult(IReadOnlyList<ExportedFile> Files, TimeSpan Elapsed, double ProgrammeSeconds, IReadOnlyList<string> Notes)
{
    /// <summary>How many times faster than playing it.</summary>
    public double Speed => Elapsed.TotalSeconds > 0 ? ProgrammeSeconds / Elapsed.TotalSeconds : 0;
}

/// <summary>
/// Renders the programme and hands it to ffmpeg while it is being rendered; nothing but the finished file
/// touches the disk. Deliveries that show the same picture are encoded together in a single pass.
/// </summary>
public sealed class Exporter(PcmStore sound)
{
    private sealed class Output
    {
        public required ExportTarget Target;
        public required VideoEncoder? Encoder;
        public required EncodingPlan Plan;
        public required string Partial;
        public LoudnessResult? Loudness;
        public Delivery Delivery => Target.Delivery;
    }

    /// <summary>Everything that changes the rendered picture. Deliveries with the same key share a pass.</summary>
    private readonly record struct PictureKey(int ShapeW, int ShapeH, ReframeMode Reframe, bool Graphics, bool Captions, string? BurnIn, bool FullColor);

    private readonly record struct SoundKey(SoundVersion Version, double? Target, double Ceiling);

    public async Task<ExportResult> RunAsync(ExportRequest request, IProgress<ExportProgress>? progress = null, CancellationToken cancellation = default)
    {
        var watch = Stopwatch.StartNew();
        var project = request.Project;
        FFmpeg.RequireFfmpeg();
        if (request.To <= request.From)
            throw new InvalidOperationException("There is nothing to export.");
        if (request.Targets.Count == 0)
            throw new InvalidOperationException("Choose at least one delivery.");

        // From here on the project can be edited without affecting the export.
        var timeline = RenderTimeline.From(project, forExport: true);
        var captions = SubtitleFile.From(project, request.From, request.To);
        var (story, brand, name) = (Serialization.ProjectJson.Clone(project.Story), project.Brand.Clone(), project.Story.Slug.Length > 0 ? project.Story.Slug : project.Name);
        double seconds = FrameRates.ToSeconds(request.To - request.From, project.Fps);

        var work = Path.Combine(Path.GetTempPath(), $"PressPlay-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var outputs = new List<Output>();
        var notes = new List<string>();
        try
        {
            foreach (var target in request.Targets)
            {
                var folder = Path.GetDirectoryName(Path.GetFullPath(target.File))!;
                Directory.CreateDirectory(folder);
                outputs.Add(new Output
                {
                    Target = target,
                    Encoder = target.Delivery.HasVideo ? await EncoderCatalog.ForAsync(target.Delivery, request.Encoder).ConfigureAwait(false) : null,
                    Plan = EncoderArguments.Plan(target.Delivery, project.Width, project.Height, project.Fps, seconds),
                    Partial = Path.Combine(folder, $".{Path.GetFileNameWithoutExtension(target.File)}.{Environment.ProcessId}.part.{target.Delivery.Container}")
                });
            }

            progress?.Report(new ExportProgress(0, "Preparing the sound", 0, 0, null));
            var tracks = await WriteSoundAsync(timeline, request, outputs, work, cancellation).ConfigureAwait(false);

            var passes = outputs.GroupBy(o => o.Delivery.HasVideo ? KeyOf(o) : (PictureKey?)null).OrderBy(g => g.Key is null ? 0 : 1).ToList();
            double totalWork = passes.Sum(WorkOf), done = 0;
            foreach (var pass in passes)
            {
                cancellation.ThrowIfCancellationRequested();
                double share = WorkOf(pass) / totalWork, before = done;
                void Report(double fraction, string stage, double fps)
                {
                    double overall = 0.02 + 0.98 * (before + share * fraction);
                    double elapsed = watch.Elapsed.TotalSeconds;
                    progress?.Report(new ExportProgress(Math.Min(1, overall), stage, fps, fps / FrameRates.Exact(project.Fps),
                        overall > 0.04 && elapsed > 1.5 ? TimeSpan.FromSeconds(elapsed * (1 - overall) / overall) : null));
                }

                var list = pass.ToList();
                try
                {
                    await RunPassAsync(timeline, request, list, tracks, story, brand, name, Report, cancellation).ConfigureAwait(false);
                }
                catch (FFmpegException ex) when (list.Any(o => o.Encoder is { IsHardware: true }) && !cancellation.IsCancellationRequested)
                {
                    // Another program may be using the card, or it doesn't accept this size. The deadline doesn't wait.
                    Log.Warn($"Hardware encoding failed, falling back to the processor. {ex.Message}\n{ex.Log}");
                    notes.Add("The GPU refused the job; the CPU encoded it.");
                    foreach (var output in list.Where(o => o.Encoder is { IsHardware: true }))
                        output.Encoder = await EncoderCatalog.BestAsync(output.Encoder!.Codec, allowHardware: false).ConfigureAwait(false);
                    await RunPassAsync(timeline, request, list, tracks, story, brand, name, Report, cancellation).ConfigureAwait(false);
                }
                done += share;
            }

            // Only now do the finished files take their final names.
            var files = new List<ExportedFile>();
            foreach (var output in outputs)
            {
                File.Move(output.Partial, output.Target.File, overwrite: true);
                string? captionFile = null;
                if (output.Delivery.WriteCaptionFile && captions.Count > 0)
                {
                    captionFile = Path.ChangeExtension(output.Target.File, ".srt");
                    SubtitleFile.Write(captionFile, captions);
                }
                files.Add(new ExportedFile(output.Delivery, output.Target.File, captionFile, new FileInfo(output.Target.File).Length, output.Encoder, output.Loudness));
            }
            progress?.Report(new ExportProgress(1, "Done", 0, 0, TimeSpan.Zero));
            var result = new ExportResult(files, watch.Elapsed, seconds, notes);
            Log.Info($"Exported {files.Count} file(s), {seconds:0.0} s of programme in {watch.Elapsed.TotalSeconds:0.0} s ({result.Speed:0.0}x) with {string.Join(", ", files.Select(f => f.Encoder?.Name).OfType<string>().Distinct())}");
            return result;
        }
        finally
        {
            foreach (var output in outputs)
                TryDelete(output.Partial);
            try { Directory.Delete(work, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Temporary files: {ex.Message}"); }
            PixelBuffer.TrimPool();
            PlanarFrame.TrimPool();
        }
    }

    private static double WorkOf(IEnumerable<Output> pass) => pass.Max(o => o.Delivery.HasVideo ? (double)o.Plan.Width * o.Plan.Height : 60_000);

    private static PictureKey KeyOf(Output o)
    {
        int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
        var d = o.Delivery;
        // 1920×1080 and 1280×720 share a shape; sizes rounded to even numbers may differ by a hair.
        int w = (int)Math.Round((double)o.Plan.Width / o.Plan.Height * 90), g = Gcd(w, 90);
        return new PictureKey(w / g, 90 / g, d.Reframe, d.IncludeGraphics, d.IncludeCaptions, d.BurnIn, EncoderArguments.WantsFullColor(d, o.Encoder!));
    }

    // ── Sound ───────────────────────────────────────────────────────────────

    private async Task<Dictionary<SoundKey, string>> WriteSoundAsync(RenderTimeline timeline, ExportRequest request, List<Output> outputs, string work, CancellationToken cancellation)
    {
        var files = new Dictionary<SoundKey, string>();
        var wanted = new List<(SoundKey Key, Output? Owner)>();
        foreach (var o in outputs.Where(o => o.Delivery.HasAudio))
        {
            wanted.Add((new SoundKey(o.Delivery.Sound, o.Delivery.LoudnessTarget, o.Delivery.PeakCeiling), o));
            if (o.Delivery.SplitTracks)
                wanted.Add((new SoundKey(SoundVersion.WithoutVoiceOver, o.Delivery.LoudnessTarget, o.Delivery.PeakCeiling), null));
        }

        double perFrame = timeline.SecondsPerFrame * AudioMixer.SampleRate;
        long from = (long)Math.Round(request.From * perFrame), to = (long)Math.Round(request.To * perFrame);
        foreach (var version in wanted.GroupBy(w => w.Key.Version))
        {
            var source = version.Key == SoundVersion.WithoutVoiceOver ? timeline.WithoutSoundOf(t => t.Role == TrackRole.Voice) : timeline;
            // Mixing waits until every file has been converted, unlike the preview.
            var mixer = await Task.Run(() => new AudioMixer(source, (m, v, a, b) => sound.GetAsync(m, v, a, b).WaitAsync(cancellation).GetAwaiter().GetResult()), cancellation).ConfigureAwait(false);
            var measured = await Task.Run(() => LoudnessMeter.Measure(mixer, from, to, cancellation), cancellation).ConfigureAwait(false);

            foreach (var group in version.GroupBy(w => w.Key))
            {
                var file = Path.Combine(work, $"sound{files.Count}.wav");
                var loudness = await Task.Run(() => SoundExport.Write(mixer, from, to, group.Key.Target, group.Key.Ceiling, file, measured, cancellation), cancellation).ConfigureAwait(false);
                files[group.Key] = file;
                foreach (var (_, owner) in group)
                    if (owner is not null)
                        owner.Loudness = loudness;
            }
        }
        return files;
    }

    // ── Pictures ────────────────────────────────────────────────────────────

    private static async Task RunPassAsync(RenderTimeline timeline, ExportRequest request, List<Output> outputs, Dictionary<SoundKey, string> tracks,
        StoryInfo story, BrandKit brand, string name, Action<double, string, double> report, CancellationToken cancellation)
    {
        bool hasVideo = outputs[0].Delivery.HasVideo, rgb = hasVideo && KeyOf(outputs[0]).FullColor;
        var largest = outputs.MaxBy(o => (long)o.Plan.Width * o.Plan.Height)!;
        int width = largest.Plan.Width, height = largest.Plan.Height, total = request.To - request.From;
        double fps = FrameRates.Exact(timeline.Fps);

        var arguments = new List<string> { "-v", "error", "-y", "-nostats", "-progress", "pipe:2" };
        foreach (var device in outputs.Where(o => o.Encoder is not null).Select(o => EncoderArguments.DeviceFor(o.Encoder!)).Where(d => d.Length > 0).DistinctBy(d => d[1]).Take(1))
            arguments.AddRange(device);

        var pipeName = $"pressplay-{Guid.NewGuid():N}";
        int frameBytes = rgb ? width * height * 4 : width * height * 3 / 2, inputs = 0;
        if (hasVideo)
        {
            arguments.AddRange(new[]
            {
                "-f", "rawvideo", "-pix_fmt", rgb ? "bgra" : "nv12", "-s", $"{width}x{height}", "-r", FrameRates.ToFfmpeg(timeline.Fps),
                "-thread_queue_size", "8", "-i", $@"\\.\pipe\{pipeName}"
            });
            inputs++;
        }

        // Sound files, and the filter that splits stereo into the mono tracks television wants.
        var audioInput = new Dictionary<SoundKey, int>();
        int InputOf(SoundKey key)
        {
            if (!audioInput.TryGetValue(key, out int index))
            {
                audioInput[key] = index = inputs++;
                arguments.AddRange(new[] { "-i", tracks[key] });
            }
            return index;
        }

        var filters = new StringBuilder();
        var maps = new List<List<string>>();
        for (int i = 0; i < outputs.Count; i++)
        {
            var d = outputs[i].Delivery;
            var map = new List<string>();
            if (d.HasVideo)
                map.AddRange(new[] { "-map", "0:v:0" });
            if (d.HasAudio)
            {
                int main = InputOf(new SoundKey(d.Sound, d.LoudnessTarget, d.PeakCeiling));
                if (d.SplitTracks)
                {
                    int second = InputOf(new SoundKey(SoundVersion.WithoutVoiceOver, d.LoudnessTarget, d.PeakCeiling));
                    filters.Append(CultureInfo.InvariantCulture, $"[{main}:a]channelsplit=channel_layout=stereo[a{i}l][a{i}r];[{second}:a]channelsplit=channel_layout=stereo[b{i}l][b{i}r];");
                    foreach (var label in new[] { $"[a{i}l]", $"[a{i}r]", $"[b{i}l]", $"[b{i}r]" })
                        map.AddRange(new[] { "-map", label });
                }
                else
                {
                    map.AddRange(new[] { "-map", $"{main}:a:0" });
                }
            }
            maps.Add(map);
        }
        if (filters.Length > 0)
            arguments.AddRange(new[] { "-filter_complex", filters.ToString().TrimEnd(';') });

        for (int i = 0; i < outputs.Count; i++)
        {
            var o = outputs[i];
            arguments.AddRange(maps[i]);
            if (o.Delivery.HasVideo)
            {
                var chain = EncoderArguments.Filters(o.Delivery, o.Encoder!, o.Plan, width, height, fps, rgb);
                if (chain.Length > 0)
                    arguments.AddRange(new[] { "-vf", chain });
                arguments.AddRange(EncoderArguments.Video(o.Delivery, o.Encoder!, o.Plan));
            }
            if (o.Delivery.HasAudio)
                arguments.AddRange(EncoderArguments.Audio(o.Delivery));
            arguments.AddRange(EncoderArguments.Container(o.Delivery, story, brand, name, o.Plan));
            arguments.Add(o.Partial);
        }

        Log.Info("ffmpeg " + string.Join(" ", arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
        using var pipe = hasVideo ? new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, Math.Min(frameBytes, 16 << 20)) : null;
        using var process = new Process { StartInfo = FFmpeg.StartInfo(FFmpeg.RequireFfmpeg(), arguments, redirectOutput: false) };
        var errors = new StringBuilder();
        long encoded = 0;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not { } line)
                return;
            // Progress arrives as key=value lines mixed with the messages.
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal))
            {
                if (long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us))
                    Interlocked.Exchange(ref encoded, us);
                return;
            }
            int equals = line.IndexOf('=');
            if (equals > 0 && line.AsSpan(0, equals).IndexOf(' ') < 0 && line.Length < 60 && !line.Contains("rror"))
                return;
            lock (errors)
                if (errors.Length < 32 * 1024)
                    errors.AppendLine(line);
        };

        process.Start();
        ChildProcesses.Track(process);
        FFmpeg.TrySetPriority(process, ProcessPriorityClass.BelowNormal);
        process.BeginErrorReadLine();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var exited = process.WaitForExitAsync(CancellationToken.None);
        _ = exited.ContinueWith(_ => { try { stop.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);

        Exception? failure = null;
        try
        {
            if (hasVideo)
            {
                await pipe!.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                var options = new RenderOptions
                {
                    Width = width,
                    Height = height,
                    Reframe = outputs[0].Delivery.Reframe,
                    IncludeGraphics = outputs[0].Delivery.IncludeGraphics,
                    IncludeCaptions = outputs[0].Delivery.IncludeCaptions,
                    BurnIn = outputs[0].Delivery.BurnIn
                };
                var stage = outputs.Count == 1 ? outputs[0].Delivery.Name : $"{outputs.Count} files at once";
                await Task.Run(() => RenderInto(pipe, timeline, request.From, request.To, options, rgb, frameBytes, (n, rate) => report((double)n / total, stage, rate), stop.Token), CancellationToken.None).ConfigureAwait(false);
                pipe.WaitForPipeDrain();
                pipe.Dispose();
            }
            else
            {
                report(0.5, outputs[0].Delivery.Name, 0);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            failure = ex;
        }
        catch (Exception)
        {
            FFmpeg.Kill(process);
            throw;
        }

        if (cancellation.IsCancellationRequested)
        {
            FFmpeg.Kill(process);
            cancellation.ThrowIfCancellationRequested();
        }

        // The picture is all there; the encoder only has to finish.
        try
        {
            await exited.WaitAsync(TimeSpan.FromMinutes(failure is null ? 10 : 0.2), cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            FFmpeg.Kill(process);
            cancellation.ThrowIfCancellationRequested();
            failure ??= ex;
        }
        process.WaitForExit(1000);

        string log;
        lock (errors)
            log = errors.ToString();
        if (failure is not null || process.ExitCode != 0)
            throw new FFmpegException($"The export failed: {(log.Length > 0 ? FFmpeg.Explain(log) : failure?.Message ?? $"ffmpeg ended with code {process.ExitCode}")}", log);
        if (log.Length > 0)
            Log.Info($"ffmpeg said: {log.Trim()}");
    }

    /// <summary>
    /// Decodes in order on this thread, puts several pictures together at once on the others and writes them
    /// out in order again.
    /// </summary>
    private static void RenderInto(Stream output, RenderTimeline timeline, int from, int to, RenderOptions options, bool rgb, int frameBytes, Action<int, double> report, CancellationToken cancellation)
    {
        int workers = Math.Clamp(Environment.ProcessorCount * 3 / 4, 2, 12), threads = Math.Max(1, Environment.ProcessorCount / workers);
        using var frames = new FrameSource(128L * 1024 * 1024);
        using var compositor = new Compositor(frames);
        using var streams = new StreamDecoder(timeline);
        options = options with { Decoder = streams };
        using var queue = new BlockingCollection<Task<PlanarFrame>>(workers + 2);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        var decoder = Task.Factory.StartNew(() =>
        {
            try
            {
                var preroll = Task.CompletedTask;
                for (int n = from; n < to; n++)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    // Get the next clips going well before they are needed.
                    if ((n - from) % 20 == 0 && preroll.IsCompleted)
                    {
                        int at = n;
                        preroll = Task.Run(() =>
                        {
                            try { compositor.Preroll(timeline, at, 250, options); }
                            catch (Exception ex) when (ex is ObjectDisposedException or IOException) { Log.Info($"Preroll: {ex.Message}"); }
                        });
                    }
                    var prepared = compositor.Prepare(timeline, n, options);
                    queue.Add(Task.Run(() => Finish(prepared), CancellationToken.None), stop.Token);
                }
                preroll.Wait(CancellationToken.None);
            }
            finally
            {
                queue.CompleteAdding();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        PlanarFrame Finish(PreparedFrame prepared)
        {
            using (prepared)
            using (PixelOps.LimitThreads(threads))
            {
                // Shots without graphics or effects go from the decoder to the encoder as they are.
                if (!rgb && prepared.TakeUntouched() is { } untouched)
                    return untouched;
                using var picture = compositor.Compose(prepared);
                return rgb ? PlanarFrame.PackRgb(picture) : PlanarFrame.FromPixels(picture);
            }
        }

        var watch = Stopwatch.StartNew();
        var recent = new Queue<(double Time, int Count)>();
        double lastReport = 0;
        int written = 0;
        try
        {
            foreach (var task in queue.GetConsumingEnumerable())
            {
                using (var picture = task.GetAwaiter().GetResult())
                {
                    cancellation.ThrowIfCancellationRequested();
                    output.Write(picture.Data, 0, frameBytes);
                }
                written++;

                double now = watch.Elapsed.TotalSeconds;
                if (now - lastReport > 0.12 || written == to - from)
                {
                    lastReport = now;
                    recent.Enqueue((now, written));
                    while (recent.Count > 2 && now - recent.Peek().Time > 3)
                        recent.Dequeue();
                    var (time, count) = recent.Count > 1 ? recent.Peek() : (0, 0);
                    report(written, now > time ? (written - count) / (now - time) : 0);
                }
            }
            decoder.GetAwaiter().GetResult();
        }
        finally
        {
            stop.Cancel();
            // Whatever is still being worked on has to end before its decoders are closed.
            try { decoder.Wait(CancellationToken.None); } catch (AggregateException) { }
            while (queue.TryTake(out var rest))
                try { rest.GetAwaiter().GetResult().Dispose(); }
                catch (Exception ex) { Log.Info($"Unfinished frame: {ex.Message}"); }
        }
        cancellation.ThrowIfCancellationRequested();
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Could not delete {path}: {ex.Message}"); }
    }

    /// <summary>File name for a delivery: SLUG_SUFFIX.ext, without characters Windows rejects.</summary>
    public static string FileNameFor(Project project, Delivery delivery)
    {
        var name = project.Story.Slug.Trim().Length > 0 ? project.Story.Slug.Trim() : project.Name.Trim();
        if (delivery.Suffix.Length > 0)
            name += "_" + delivery.Suffix;
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '-');
        return (name.Length > 0 ? name : "PressPlay") + "." + delivery.Container;
    }
}
