using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using PressPlay.Common;
using PressPlay.Media;

namespace PressPlay.Export;

public enum EncoderKind
{
    Software,
    Nvidia,
    Intel,
    Amd,
    Windows,
    Vulkan,
    Direct3D,
    Other
}

/// <summary>One of the video encoders built into ffmpeg.</summary>
/// <param name="Name">What ffmpeg calls it, e.g. h264_nvenc.</param>
/// <param name="Codec">The format it writes, e.g. h264.</param>
public sealed record VideoEncoder(string Name, string Description, string Codec)
{
    public EncoderKind Kind { get; } = Name switch
    {
        _ when Name.EndsWith("_nvenc") => EncoderKind.Nvidia,
        _ when Name.EndsWith("_qsv") => EncoderKind.Intel,
        _ when Name.EndsWith("_amf") => EncoderKind.Amd,
        _ when Name.EndsWith("_mf") => EncoderKind.Windows,
        _ when Name.EndsWith("_vulkan") => EncoderKind.Vulkan,
        _ when Name.EndsWith("_d3d12va") => EncoderKind.Direct3D,
        _ when Name.EndsWith("_vaapi") || Name.EndsWith("_v4l2m2m") || Name.EndsWith("_omx") || Name.EndsWith("_videotoolbox") => EncoderKind.Other,
        _ => EncoderKind.Software
    };

    /// <summary>Runs on the graphics card or on a dedicated chip.</summary>
    public bool IsHardware => Kind != EncoderKind.Software;

    public string CodecLabel => EncoderCatalog.CodecName(Codec);

    public string EngineLabel => Kind switch
    {
        EncoderKind.Nvidia => "NVIDIA NVENC",
        EncoderKind.Intel => "Intel Quick Sync",
        EncoderKind.Amd => "AMD AMF",
        EncoderKind.Windows => "Windows Media Foundation",
        EncoderKind.Vulkan => "Vulkan",
        EncoderKind.Direct3D => "Direct3D 12",
        EncoderKind.Other => Name[(Name.LastIndexOf('_') + 1)..],
        _ => $"processor ({Name})"
    };

    public string Label => $"{CodecLabel} · {EngineLabel}";
}

/// <summary>
/// Knows which encoders this copy of ffmpeg has and which of them really work on this computer. ffmpeg
/// lists NVIDIA encoders on a laptop without an NVIDIA card, so the only way to know is to try.
/// </summary>
public static partial class EncoderCatalog
{
    private static readonly ConcurrentDictionary<(string Ffmpeg, string Encoder), Lazy<Task<bool>>> Tests = new();
    private static readonly SemaphoreSlim Slots = new(3);
    private static (string Ffmpeg, Task<IReadOnlyList<VideoEncoder>> List)? _list;

    /// <summary>From fastest to slowest.</summary>
    private static readonly EncoderKind[] Preference = { EncoderKind.Nvidia, EncoderKind.Intel, EncoderKind.Amd, EncoderKind.Direct3D, EncoderKind.Vulkan, EncoderKind.Windows };

    private static readonly Dictionary<string, string[]> SoftwareFor = new()
    {
        ["h264"] = new[] { "libx264", "libopenh264" },
        ["hevc"] = new[] { "libx265", "libkvazaar" },
        ["av1"] = new[] { "libsvtav1", "librav1e", "libaom-av1" },
        ["vp9"] = new[] { "libvpx-vp9" },
        ["vp8"] = new[] { "libvpx" },
        ["mpeg2video"] = new[] { "mpeg2video" },
        ["prores"] = new[] { "prores_ks", "prores" },
        ["dnxhd"] = new[] { "dnxhd" },
        ["mjpeg"] = new[] { "mjpeg" }
    };

    [GeneratedRegex(@"^\s*V[\w.]{5}\s+(\S+)\s+(.*?)\s*(?:\(codec (\S+)\))?\s*$")]
    private static partial Regex EncoderLine();

    public static string CodecName(string codec) => codec switch
    {
        "h264" => "H.264",
        "hevc" => "H.265 / HEVC",
        "av1" => "AV1",
        "vp9" => "VP9",
        "vp8" => "VP8",
        "mpeg2video" => "MPEG-2",
        "mpeg4" => "MPEG-4",
        "prores" => "ProRes",
        "dnxhd" => "DNxHD / DNxHR",
        "mjpeg" => "Motion JPEG",
        _ => codec.ToUpperInvariant()
    };

    /// <summary>Every video encoder of the installed ffmpeg.</summary>
    public static Task<IReadOnlyList<VideoEncoder>> ListAsync()
    {
        var ffmpeg = FFmpeg.RequireFfmpeg();
        lock (Tests)
        {
            if (_list is { } known && known.Ffmpeg == ffmpeg && !known.List.IsFaulted && !known.List.IsCanceled)
                return known.List;
            var list = LoadAsync(ffmpeg);
            _list = (ffmpeg, list);
            return list;
        }
    }

    private static async Task<IReadOnlyList<VideoEncoder>> LoadAsync(string ffmpeg)
    {
        var result = await FFmpeg.RunAsync(ffmpeg, new[] { "-hide_banner", "-encoders" }).ConfigureAwait(false);
        result.ThrowIfFailed("ffmpeg doesn't list its encoders");
        return Parse(result.Output);
    }

    internal static List<VideoEncoder> Parse(string output)
    {
        var list = new List<VideoEncoder>();
        bool started = false;
        foreach (var line in output.Split('\n'))
        {
            // The legend above the dashes looks like the list itself.
            if (!started)
            {
                started = line.TrimStart().StartsWith("------", StringComparison.Ordinal);
                continue;
            }
            var match = EncoderLine().Match(line.TrimEnd('\r'));
            if (match.Success)
                list.Add(new VideoEncoder(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Success ? match.Groups[3].Value : match.Groups[1].Value));
        }
        return list;
    }

    /// <summary>Encodes a handful of frames to find out. The answer is remembered until ffmpeg changes.</summary>
    public static Task<bool> WorksAsync(VideoEncoder encoder)
    {
        if (!encoder.IsHardware)
            return Task.FromResult(true);
        if (encoder.Kind == EncoderKind.Other || !FFmpeg.IsAvailable)
            return Task.FromResult(false);
        var ffmpeg = FFmpeg.RequireFfmpeg();
        return Tests.GetOrAdd((ffmpeg, encoder.Name), _ => new Lazy<Task<bool>>(() => Task.Run(() => TestAsync(ffmpeg, encoder)))).Value;
    }

    private static async Task<bool> TestAsync(string ffmpeg, VideoEncoder encoder)
    {
        await Slots.WaitAsync().ConfigureAwait(false);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var arguments = new List<string> { "-v", "error", "-nostdin" };
            arguments.AddRange(EncoderArguments.DeviceFor(encoder));
            arguments.AddRange(new[] { "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=25" });
            arguments.AddRange(new[] { "-vf", EncoderArguments.UploadFor(encoder) is { Length: > 0 } upload ? upload : "format=nv12" });
            arguments.AddRange(new[] { "-frames:v", "6", "-c:v", encoder.Name });
            if (encoder.Kind == EncoderKind.Windows)
                arguments.AddRange(new[] { "-hw_encoding", "1" });
            arguments.AddRange(new[] { "-f", "null", "-" });
            var result = await FFmpeg.RunAsync(ffmpeg, arguments, timeout.Token).ConfigureAwait(false);
            Log.Info($"Encoder {encoder.Name}: {(result.Succeeded ? "works" : FFmpeg.Explain(result.Errors))}");
            return result.Succeeded;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or System.ComponentModel.Win32Exception)
        {
            Log.Info($"Encoder {encoder.Name}: {ex.Message}");
            return false;
        }
        finally
        {
            Slots.Release();
        }
    }

    /// <summary>The quickest encoder for a format on this computer.</summary>
    public static async Task<VideoEncoder> BestAsync(string codec, bool allowHardware = true)
    {
        var list = await ListAsync().ConfigureAwait(false);
        if (allowHardware)
        {
            var candidates = list.Where(e => e.Codec == codec && Preference.Contains(e.Kind)).OrderBy(e => Array.IndexOf(Preference, e.Kind)).ToList();
            var tests = candidates.Select(WorksAsync).ToList();
            for (int i = 0; i < candidates.Count; i++)
                if (await tests[i].ConfigureAwait(false))
                    return candidates[i];
        }
        return SoftwareEncoder(list, codec) ?? throw new FFmpegException($"This copy of ffmpeg can't write {CodecName(codec)}.");
    }

    private static VideoEncoder? SoftwareEncoder(IReadOnlyList<VideoEncoder> list, string codec)
    {
        foreach (var name in SoftwareFor.GetValueOrDefault(codec, new[] { codec }))
            if (list.FirstOrDefault(e => e.Name == name) is { } encoder)
                return encoder;
        return list.FirstOrDefault(e => e.Codec == codec && !e.IsHardware);
    }

    /// <summary>
    /// The encoder for a delivery. The preference ("auto", "software" or an encoder name) is honoured if it
    /// writes the format the delivery needs; otherwise the best one for that format is used.
    /// </summary>
    public static async Task<VideoEncoder> ForAsync(Delivery delivery, string preference)
    {
        var list = await ListAsync().ConfigureAwait(false);
        if (delivery.Encoder is { Length: > 0 } fixedName)
            return list.FirstOrDefault(e => e.Name == fixedName) ?? await BestAsync(delivery.Codec).ConfigureAwait(false);
        if (list.FirstOrDefault(e => e.Name == preference) is { } chosen && chosen.Codec == delivery.Codec && await WorksAsync(chosen).ConfigureAwait(false))
            return chosen;
        return await BestAsync(delivery.Codec, allowHardware: preference != "software" && !delivery.NeedsSoftware).ConfigureAwait(false);
    }

    /// <summary>Tries the encoders people are going to need, so the export window has the answer ready.</summary>
    public static async Task WarmUpAsync()
    {
        try
        {
            if (!FFmpeg.IsAvailable)
                return;
            var list = await ListAsync().ConfigureAwait(false);
            await Task.WhenAll(list.Where(e => e.Codec is "h264" or "hevc" or "av1" && e.IsHardware).Select(WorksAsync)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FFmpegException or IOException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"Encoders: {ex.Message}");
        }
    }
}
