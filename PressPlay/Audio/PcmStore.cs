using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using PressPlay.Common;
using PressPlay.Media;
using PressPlay.Rendering;

namespace PressPlay.Audio;

/// <summary>
/// Converts the sound of every file in use to one format, once, and keeps it on disk. Mixing then never
/// has to deal with codecs, sample rates or seeking, which is where the clicks and drift used to come from.
/// </summary>
public sealed class PcmStore : IDisposable
{
    private readonly record struct Key(string Path, string Variant, int Region);

    /// <summary>Processed sound is made in stretches of this many seconds, enough to trim a clip without redoing it.</summary>
    private const double RegionSeconds = 30;

    private readonly ConcurrentDictionary<Key, Lazy<Task<PcmAudio?>>> _jobs = new();
    private readonly SemaphoreSlim _slots = new(Math.Clamp(Environment.ProcessorCount / 3, 1, 3));
    private readonly CancellationTokenSource _closing = new();

    /// <summary>Raised on a background thread when the sound of a file is ready. The argument is its path.</summary>
    public event Action<string>? Ready;

    /// <summary>The sound if it is ready; otherwise null, and it starts being prepared.</summary>
    public PcmAudio? TryGet(RenderMedia media, AudioVariant variant, double fromSeconds, double toSeconds)
    {
        var task = GetAsync(media, variant, fromSeconds, toSeconds);
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    public Task<PcmAudio?> GetAsync(RenderMedia media, AudioVariant variant, double fromSeconds, double toSeconds)
    {
        if (!media.IsAvailable || !media.Info.HasAudio || variant.Speed <= 0)
            return Task.FromResult<PcmAudio?>(null);

        var (from, length, region) = RegionFor(variant, fromSeconds, toSeconds, media.Info.Duration);
        var key = new Key(media.Path, variant.Key, region);
        var job = _jobs.GetOrAdd(key, _ => new Lazy<Task<PcmAudio?>>(() => Task.Run(() => MakeAsync(media, variant, from, length))));
        return job.Value;
    }

    public bool IsPending(RenderMedia media) =>
        _jobs.TryGetValue(new Key(media.Path, "", 0), out var job) && job.IsValueCreated && !job.Value.IsCompleted;

    private static (double From, double Length, int Id) RegionFor(AudioVariant variant, double from, double to, double duration)
    {
        if (variant.IsPlain || duration <= RegionSeconds * 2)
            return (0, 0, 0);
        int first = Math.Max(0, (int)Math.Floor((from - 3) / RegionSeconds)), last = Math.Max(first + 1, (int)Math.Ceiling((to + 3) / RegionSeconds));
        return (first * RegionSeconds, (last - first) * RegionSeconds, first * 100_000 + last);
    }

    private async Task<PcmAudio?> MakeAsync(RenderMedia media, AudioVariant variant, double from, double length)
    {
        var name = MediaProbe.CacheKey(media.Path, string.Create(CultureInfo.InvariantCulture, $"pcm4|{variant.Key}|{from}|{length}|{media.Info.AudioChannels}{media.Info.HasSeparateMonoTracks}"));
        var target = Path.Combine(AppPaths.AudioCache, name + ".pcm");
        try
        {
            if (!File.Exists(target))
            {
                if (!FFmpeg.IsAvailable)
                    return null;
                await _slots.WaitAsync(_closing.Token).ConfigureAwait(false);
                try
                {
                    var partial = $"{target}.{Environment.ProcessId}.part";
                    var result = await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), Arguments(media, variant, from, length, partial), _closing.Token, priority: ProcessPriorityClass.BelowNormal).ConfigureAwait(false);
                    result.ThrowIfFailed("The sound can't be read");
                    File.Move(partial, target, overwrite: true);
                }
                finally
                {
                    _slots.Release();
                }
            }
            else
            {
                // Tells the cache cleaner that it is in use.
                File.SetLastAccessTimeUtc(target, DateTime.UtcNow);
            }

            var audio = new PcmAudio(target, from, variant.Speed);
            Ready?.Invoke(media.Path);
            return audio;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is FFmpegException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"Sound of {Path.GetFileName(media.Path)}: {ex.Message}");
            return null;
        }
    }

    private static List<string> Arguments(RenderMedia media, AudioVariant variant, double from, double length, string target)
    {
        var arguments = new List<string> { "-v", "error", "-nostdin", "-y" };
        if (length > 0)
            arguments.AddRange(new[] { "-ss", from.ToString("0.###", CultureInfo.InvariantCulture), "-t", length.ToString("0.###", CultureInfo.InvariantCulture) });
        arguments.AddRange(new[] { "-i", media.Path });

        // Holes and late starts are filled with silence so that sound and picture share the same clock.
        var conform = "aresample=48000:async=1:min_hard_comp=0.1:first_pts=0";
        // Left to itself ffmpeg takes 3 dB off a mono microphone when it puts it on both sides.
        if (media.Info.AudioChannels == 1)
            conform = "pan=stereo|c0=c0|c1=c0," + conform;
        var tail = variant.Filters is { Length: > 0 } filters ? $",aformat=sample_fmts=fltp:channel_layouts=stereo,{filters}" : "";
        if (media.Info.HasSeparateMonoTracks)
            arguments.AddRange(new[] { "-filter_complex", $"[0:a:0][0:a:1]amerge=inputs=2,pan=stereo|c0=c0|c1=c1,{conform}{tail}[out]", "-map", "[out]" });
        else
            arguments.AddRange(new[] { "-map", "0:a:0", "-af", conform + tail });

        arguments.AddRange(new[] { "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", "-f", "s16le", target });
        return arguments;
    }

    /// <summary>Forgets a file that was replaced or relinked. Its data stays mapped until nobody uses it.</summary>
    public void Forget(string path)
    {
        foreach (var key in _jobs.Keys)
            if (string.Equals(key.Path, path, StringComparison.OrdinalIgnoreCase))
                _jobs.TryRemove(key, out _);
    }

    /// <summary>Deletes the least recently used files until the folder is small enough. Files in use are skipped.</summary>
    public static void TrimCache(string folder, long maxBytes)
    {
        try
        {
            var files = new DirectoryInfo(folder).GetFiles().OrderBy(f => f.LastAccessTimeUtc).ToList();
            long total = files.Sum(f => f.Length);
            foreach (var file in files)
            {
                bool leftover = file.Extension == ".part" && file.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-6);
                if (total <= maxBytes && !leftover)
                    continue;
                try
                {
                    long size = file.Length;
                    file.Delete();
                    total -= size;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Open in this or another window.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Cache cleaning: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _closing.Cancel();
        foreach (var job in _jobs.Values)
            if (job.IsValueCreated && job.Value.IsCompletedSuccessfully)
                job.Value.Result?.Dispose();
        _jobs.Clear();
    }
}
