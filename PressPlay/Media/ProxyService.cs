using System.Diagnostics;
using System.Globalization;
using System.IO;
using PressPlay.Common;
using PressPlay.Models;

namespace PressPlay.Media;

/// <summary>
/// Makes 540-line copies of heavy footage, one at a time and at low priority, so that 4K phone video can
/// be edited on an ordinary laptop. The export always goes back to the originals.
/// </summary>
public sealed class ProxyService : IDisposable
{
    private readonly SemaphoreSlim _slot = new(1);
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<string, Task<string?>> _jobs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>File and completed fraction. Raised on a background thread.</summary>
    public event Action<string, double>? Progress;

    public static string PathFor(string original) => Path.Combine(AppPaths.ProxyCache, MediaProbe.CacheKey(original, "proxy4") + ".mp4");

    /// <summary>The copy made earlier, if there is one.</summary>
    public static string? Existing(string original)
    {
        try
        {
            var path = PathFor(original);
            if (!File.Exists(path))
                return null;
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task<string?> GetAsync(string original, MediaInfo info)
    {
        lock (_jobs)
        {
            if (_jobs.TryGetValue(original, out var job) && !(job.IsCompleted && job.Result is null))
                return job;
            return _jobs[original] = Task.Run(() => MakeAsync(original, info));
        }
    }

    private async Task<string?> MakeAsync(string original, MediaInfo info)
    {
        if (Existing(original) is { } ready)
            return ready;
        if (!FFmpeg.IsAvailable || !info.HasVideo || info.IsImage)
            return null;
        try
        {
            await _slot.WaitAsync(_closing.Token).ConfigureAwait(false);
            try
            {
                var target = PathFor(original);
                var partial = target + ".part.mp4";
                var watch = Stopwatch.StartNew();
                // The graphics card decodes 4K much faster, but not every file: then the processor does it.
                if (!await TryAsync(original, info, partial, "auto").ConfigureAwait(false) && !await TryAsync(original, info, partial, null).ConfigureAwait(false))
                    return null;
                File.Move(partial, target, overwrite: true);
                Log.Info($"Editing copy of {Path.GetFileName(original)} made in {watch.Elapsed.TotalSeconds:0.0} s");
                return target;
            }
            finally
            {
                _slot.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"Editing copy of {Path.GetFileName(original)}: {ex.Message}");
            return null;
        }
    }

    private async Task<bool> TryAsync(string original, MediaInfo info, string target, string? decoder)
    {
        var arguments = new List<string> { "-v", "error", "-nostdin", "-y", "-progress", "pipe:2" };
        if (decoder is not null)
            arguments.AddRange(new[] { "-hwaccel", decoder });

        var filters = new List<string>();
        if (info.IsInterlaced)
            filters.Add("yadif=0");
        double scale = Math.Min(1, 540.0 / Math.Max(2, Math.Min(info.Width, info.Height)));
        filters.Add(PressPlay.Rendering.StreamDecoder.ScaleFilter(info, (int)Math.Round(info.Width * scale / 2) * 2, (int)Math.Round(info.Height * scale / 2) * 2));
        filters.Add("format=yuv420p,setpts=PTS-STARTPTS");
        arguments.AddRange(new[]
        {
            "-i", original, "-map", "0:v:0", "-an", "-sn", "-dn", "-map_metadata", "-1", "-vf", string.Join(",", filters), "-fps_mode", "passthrough",
            // Key frames twice a second make the playhead jump instantly.
            "-c:v", "libx264", "-preset", "ultrafast", "-tune", "fastdecode", "-crf", "23", "-g", "12", "-bf", "0",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-video_track_timescale", "90000", target
        });

        var result = await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), arguments, _closing.Token, line =>
        {
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out long time) && info.Duration > 0)
                Progress?.Invoke(original, Math.Clamp(time / 1e6 / info.Duration, 0, 1));
        }, ProcessPriorityClass.BelowNormal).ConfigureAwait(false);
        if (result.Succeeded && File.Exists(target) && new FileInfo(target).Length > 0)
            return true;
        Log.Info($"Editing copy with decoder '{decoder ?? "software"}' failed: {FFmpeg.Explain(result.Errors)}");
        return false;
    }

    public void Dispose() => _closing.Cancel();
}
