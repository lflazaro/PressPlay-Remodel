using System.Diagnostics;
using System.Globalization;
using System.IO;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Tests;

/// <summary>Small synthetic files made with ffmpeg the first time they are needed.</summary>
internal static class TestMedia
{
    // Change the number when a recipe changes.
    private static readonly string Folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "PressPlay.Tests.4")).FullName;
    private static readonly object Gate = new();

    static TestMedia() => FFmpeg.Locate();

    public static bool HasFfmpeg => FFmpeg.IsAvailable;

    /// <summary>Flat grey pictures. The brightness is the frame number: luma = 16 + 2·n.</summary>
    public static string Counter(string fps, int frames = 100) =>
        Make($"counter_{fps.Replace('/', '_')}_{frames}.mp4", $"-f lavfi -i color=c=black:s=320x180:r={fps} -vf geq=lum='16+2*N':cb=128:cr=128,format=yuv420p -frames:v {frames} -c:v libx264 -qp 0 -preset fast -g 50");

    /// <summary>25 fps with holes: only every third picture after the first second. Luma still tells the original number.</summary>
    public static string VariableRate() =>
        Make("variable.mp4", "-f lavfi -i color=c=black:s=320x180:r=25 -vf geq=lum='16+2*N':cb=128:cr=128,format=yuv420p,select='lt(n\\,25)+not(mod(n\\,3))' -fps_mode vfr -frames:v 50 -c:v libx264 -qp 0 -preset fast");

    /// <summary>Left half red, right half blue, 640×360.</summary>
    public static string TwoColors() =>
        Make("twocolors.mp4", "-f lavfi -i color=c=0xC8102E:s=320x360:r=25 -f lavfi -i color=c=0x1040C0:s=320x360:r=25 -filter_complex [0][1]hstack,scale=out_color_matrix=bt709:out_range=tv,format=yuv420p -t 2 -colorspace bt709 -color_primaries bt709 -color_trc bt709 -c:v libx264 -qp 0");

    /// <summary>The same, stored on its side as phones do.</summary>
    public static string Rotated()
    {
        var source = TwoColors();
        return Make("rotated.mp4", $"-display_rotation 90 -i \"{source}\" -c copy");
    }

    /// <summary>A white flash and a beep at the start of every second, 6 s.</summary>
    public static string FlashAndBeep() =>
        Make("sync.mp4", "-f lavfi -i color=c=black:s=320x180:r=25 -f lavfi -i aevalsrc='0.8*sin(2*PI*1000*t)*lt(mod(t\\,1)\\,0.04)':s=48000 -vf geq=lum='if(eq(mod(N\\,25)\\,0)\\,235\\,16)':cb=128:cr=128,format=yuv420p -t 6 -c:v libx264 -qp 0 -c:a aac -b:a 192k");

    /// <summary>400 Hz on the left, 1000 Hz on the right, 5 s.</summary>
    public static string StereoTone() =>
        Make("tones.wav", "-f lavfi -i sine=f=400:r=44100:d=5 -f lavfi -i sine=f=1000:r=44100:d=5 -filter_complex [0][1]amerge=inputs=2,volume=4 -c:a pcm_s16le");

    public static string Make(string name, string arguments)
    {
        var path = Path.Combine(Folder, name);
        lock (Gate)
        {
            if (File.Exists(path))
                return path;
            var partial = Path.Combine(Folder, "making_" + name);
            using var process = Process.Start(new ProcessStartInfo(FFmpeg.RequireFfmpeg(), $"-v error -y {arguments.Replace("'", "")} \"{partial}\"") { RedirectStandardError = true, CreateNoWindow = true })!;
            var errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, errors);
            File.Move(partial, path);
            return path;
        }
    }

    public static ProjectClip Clip(string path) => new(path) { Info = MediaProbe.ProbeAsync(path).GetAwaiter().GetResult() };

    /// <summary>Which counter picture this is, from the brightness of its middle.</summary>
    public static unsafe int CounterOf(PixelBuffer picture)
    {
        byte* p = picture.Row(picture.Height / 2) + picture.Width / 2 * 4;
        return (int)Math.Round(p[1] * 219 / 255.0 / 2);
    }

    public static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Runs only where ffmpeg is installed.</summary>
public sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        if (!TestMedia.HasFfmpeg)
            Skip = "ffmpeg isn't installed.";
    }
}

public sealed class FfmpegTheoryAttribute : TheoryAttribute
{
    public FfmpegTheoryAttribute()
    {
        if (!TestMedia.HasFfmpeg)
            Skip = "ffmpeg isn't installed.";
    }
}
