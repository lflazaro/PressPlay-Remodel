using System.Globalization;
using System.Text.RegularExpressions;
using PressPlay.Media;

namespace PressPlay.Recording;

/// <summary>A camera or a microphone.</summary>
/// <param name="Id">Tells apart two cameras of the same model.</param>
public sealed record CaptureDevice(string Id, string Name, bool IsCamera);

/// <summary>A size and a speed that a camera offers.</summary>
/// <param name="Format">How the pictures come out of the camera: a codec such as mjpeg, or a pixel format.</param>
public sealed record CameraMode(int Width, int Height, double Fps, string Format, bool IsCompressed)
{
    public string Label => $"{Width} × {Height}, {Fps.ToString("0.##", CultureInfo.InvariantCulture)} fps";
}

/// <summary>How to open a camera in ffmpeg.</summary>
/// <param name="Arguments">Everything up to the input itself.</param>
/// <param name="Video">Where the pictures are, as in the -map option.</param>
/// <param name="Audio">Where the sound is; empty without a microphone.</param>
public sealed record CaptureInput(IReadOnlyList<string> Arguments, string Video, string Audio);

/// <summary>The cameras and microphones of the computer. Tests use ones that aren't real.</summary>
public interface ICaptureDevices
{
    Task<IReadOnlyList<CaptureDevice>> ListAsync();
    Task<IReadOnlyList<CameraMode>> ModesAsync(CaptureDevice camera);
    CaptureInput Input(CaptureDevice camera, CameraMode? mode, CaptureDevice? microphone);
}

/// <summary>What is connected, through DirectShow: webcams, capture cards and phones used as a camera.</summary>
public sealed partial class DirectShowDevices : ICaptureDevices
{
    /// <summary>What Windows calls the group of all cameras, in the name of a virtual one.</summary>
    private const string CameraGroup = "860BB310-5D01-11D0-BD3B-00A0C911CE86";

    public async Task<IReadOnlyList<CaptureDevice>> ListAsync() =>
        ParseDevices((await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" })).Errors);

    public async Task<IReadOnlyList<CameraMode>> ModesAsync(CaptureDevice camera)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            return ParseModes((await FFmpeg.RunAsync(FFmpeg.RequireFfmpeg(), new[] { "-hide_banner", "-f", "dshow", "-list_options", "true", "-i", "video=" + camera.Id }, limit.Token)).Errors);
        }
        catch (OperationCanceledException)
        {
            // Some drivers never answer. The camera can still work with what it does by default.
            return Array.Empty<CameraMode>();
        }
    }

    public CaptureInput Input(CaptureDevice camera, CameraMode? mode, CaptureDevice? microphone)
    {
        var list = new List<string> { "-f", "dshow", "-rtbufsize", "300M", "-thread_queue_size", "1024" };
        // The driver keeps half a second of sound otherwise.
        if (microphone is not null) list.AddRange(new[] { "-audio_buffer_size", "50" });
        if (mode is not null)
            list.AddRange(new[] { "-video_size", $"{mode.Width}x{mode.Height}", "-framerate", mode.Fps.ToString("0.###", CultureInfo.InvariantCulture), mode.IsCompressed ? "-vcodec" : "-pixel_format", mode.Format });
        list.AddRange(new[] { "-i", $"video={camera.Id}{(microphone is null ? "" : $":audio={microphone.Id}")}" });
        return new CaptureInput(list, "0:v:0", microphone is null ? "" : "0:a:0");
    }

    // ── What ffmpeg answers ─────────────────────────────────────────────────

    internal static IReadOnlyList<CaptureDevice> ParseDevices(string log)
    {
        var list = new List<CaptureDevice>();
        string? name = null, kind = null;
        // Old versions of ffmpeg have a title for each group instead of saying what each device is.
        string group = "";
        void Add(string id)
        {
            if (name is null)
                return;
            bool isCamera = kind is null ? group == "video" : kind.Contains("video") || kind == "none" && id.Contains(CameraGroup, StringComparison.OrdinalIgnoreCase);
            if (isCamera || (kind ?? group) == "audio") list.Add(new CaptureDevice(id.Length > 0 ? id : name, name, isCamera));
            name = null;
        }
        foreach (var line in log.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (AlternativeName().Match(line) is { Success: true } other)
            {
                Add(other.Groups[1].Value);
                continue;
            }
            if (line.Contains("DirectShow video devices")) (group, _) = ("video", 0);
            else if (line.Contains("DirectShow audio devices")) (group, _) = ("audio", 0);
            else if (DeviceName().Match(line) is { Success: true } device)
            {
                Add("");
                (name, kind) = (device.Groups[1].Value, device.Groups[2].Success ? device.Groups[2].Value : null);
            }
        }
        Add("");
        return list;
    }

    /// <summary>Sizes from the largest to the smallest, each with the fastest speed it has.</summary>
    internal static IReadOnlyList<CameraMode> ParseModes(string log)
    {
        static double Number(Group group) => double.Parse(group.Value, CultureInfo.InvariantCulture);
        return ModeLine().Matches(log).Select(m => new CameraMode((int)Number(m.Groups[3]), (int)Number(m.Groups[4]), Number(m.Groups[5]), m.Groups[2].Value, m.Groups[1].Value == "vcodec"))
            .Where(m => m is { Width: >= 160, Height: >= 120, Fps: >= 1 })
            .GroupBy(m => (m.Width, m.Height))
            // With the same speed, pictures that weren't compressed are better.
            .Select(g => g.OrderByDescending(m => Math.Round(m.Fps)).ThenBy(m => m.IsCompressed).First())
            .OrderByDescending(m => m.Width * m.Height).ToList();
    }

    /// <summary>The largest one up to Full HD that moves naturally.</summary>
    internal static CameraMode? BestMode(IReadOnlyList<CameraMode> modes) =>
        modes.FirstOrDefault(m => m is { Height: <= 1088, Fps: >= 23.9 }) ?? modes.FirstOrDefault(m => m.Fps >= 23.9) ?? modes.FirstOrDefault();

    [GeneratedRegex(@"^\s*\[[^\]]*\]\s+""(.+)""(?:\s+\(([a-z, ]+)\))?\s*$")]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"Alternative name ""(.+)""\s*$")]
    private static partial Regex AlternativeName();

    [GeneratedRegex(@"(vcodec|pixel_format)=(\S+)\s+min s=\d+x\d+ fps=\S+ max s=(\d+)x(\d+) fps=([\d.]+)")]
    private static partial Regex ModeLine();
}
