using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using PressPlay.Models;

namespace PressPlay.Media;

/// <summary>Something that a file tells about its own origin.</summary>
public sealed record OriginSign(bool IsWarning, string Title, string Detail);

/// <summary>
/// What can be known of where a file comes from without leaving the program. It never says that something is
/// true or false: it says what to ask.
/// </summary>
public static partial class Verification
{
    /// <summary>Programs that leave their name in the files they write.</summary>
    private static readonly (string Mark, string Name)[] Editors =
    {
        ("premiere", "Adobe Premiere"), ("after effects", "Adobe After Effects"), ("photoshop", "Adobe Photoshop"), ("lightroom", "Adobe Lightroom"), ("media encoder", "Adobe Media Encoder"), ("davinci", "DaVinci Resolve"),
        ("final cut", "Final Cut"), ("imovie", "iMovie"), ("capcut", "CapCut"), ("inshot", "InShot"), ("handbrake", "HandBrake"), ("vegas", "Vegas"), ("avid", "Avid"), ("filmora", "Filmora"), ("gimp", "GIMP"),
        ("snapseed", "Snapseed"), ("canva", "Canva"), ("obs", "OBS, which records the screen"), ("camtasia", "Camtasia, which records the screen"), ("midjourney", "Midjourney, which makes pictures from words"),
        ("dall", "DALL·E, which makes pictures from words"), ("stable diffusion", "Stable Diffusion, which makes pictures from words"), ("firefly", "Adobe Firefly, which makes pictures from words"), ("sora", "Sora, which makes video from words")
    };

    [GeneratedRegex(@"\b(lavf|lavc|libavformat|ffmpeg|gpac|mp4box)", RegexOptions.IgnoreCase)]
    private static partial Regex ConverterMark();

    public static List<OriginSign> SignsOf(MediaInfo info, DateTime nowUtc)
    {
        var signs = new List<OriginSign>();
        void Warn(string title, string detail) => signs.Add(new OriginSign(true, title, detail));
        void Good(string title, string detail) => signs.Add(new OriginSign(false, title, detail));

        var created = info.CreationTimeUtc is { } c && c.Year > 1971 ? c : (DateTime?)null;
        bool hasOrigin = info.Device.Length > 0 || info.Location.Length > 0;
        if (hasOrigin && created is not null)
            Good("Looks like a camera original", "Date and device are there, but both can be edited.");
        else if (created is null && !hasOrigin)
            Warn("No date, place or device", "Typical of social media copies. Ask for the original file.");

        if (Editors.FirstOrDefault(e => Regex.IsMatch(info.Software, $@"\b{Regex.Escape(e.Mark)}", RegexOptions.IgnoreCase)).Name is { } editor)
            Warn($"It has been through {editor}", "Ask for the unedited material.");
        else if (ConverterMark().IsMatch(info.Software) && !hasOrigin)
            Warn("A program wrote it, not a camera", "Downloaded, converted or a screen recording: an earlier copy exists.");

        if (created is { } date)
        {
            if (date > nowUtc.AddHours(26))
                Warn("Recorded in the future", "The device's clock was wrong.");
            else if (info.FileTimeUtc.Year > 1971 && date > info.FileTimeUtc.AddHours(26))
                Warn("Recorded after the file was written", "One of the two dates is false.");
        }

        if (info.HasVideo && !info.IsImage && !hasOrigin && Math.Min(info.Width, info.Height) is > 0 and < 700)
            Warn("It is small for a camera of today", $"{info.Width}×{info.Height} is typical of messaging apps. Ask for a larger copy.");
        if (info.IsVariableFrameRate && !hasOrigin)
            Warn("Its pictures aren't evenly spaced", "Usual in phone and screen recordings.");
        if (info is { HasVideo: true, IsImage: false, HasAudio: false })
            Warn("It has no sound", "It may have been removed on purpose.");
        return signs;
    }

    /// <summary>Latitude and longitude, if the text of the location has them.</summary>
    public static (double Latitude, double Longitude)? CoordinatesOf(string location)
    {
        var match = Coordinates().Match(location);
        if (!match.Success)
            return null;
        double latitude = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), longitude = double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        return Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180 ? (latitude, longitude) : null;
    }

    [GeneratedRegex(@"(-?\d{1,2}(?:\.\d+)?)\s*[,;\s]\s*(-?\d{1,3}(?:\.\d+)?)")]
    private static partial Regex Coordinates();

    /// <summary>Everything in writing, to keep it with the story or to send it to the desk.</summary>
    public static string Report(ProjectClip clip, IEnumerable<OriginSign> signs, string? sha256, DateTime now)
    {
        var info = clip.Info;
        var text = new StringBuilder();
        void Line(string name, string value)
        {
            if (value.Trim().Length > 0) text.AppendLine($"{name}: {value.Trim()}");
        }
        text.AppendLine($"Verification of “{clip.DisplayName}”, {now:g}").AppendLine();
        Line("File", clip.FilePath);
        Line("Size", $"{info.FileSize:N0} bytes");
        Line("SHA-256", sha256 ?? "");
        Line("Recorded", info.CreationTimeUtc is { } created ? $"{created.ToLocalTime():F} (according to the file)" : "the file doesn't say");
        Line("Place", info.Location.Length > 0 ? $"{info.Location} (according to the file)" : "the file doesn't say");
        Line("Device", info.Device);
        Line("Software", info.Software);
        Line("Format", clip.TechnicalSummary);
        text.AppendLine();
        foreach (var sign in signs)
            text.AppendLine($"{(sign.IsWarning ? "!" : "·")} {sign.Title}. {sign.Detail}");
        text.AppendLine();
        Line("Supplied by", clip.Source);
        Line("What it shows and where", clip.Location);
        Line("Permission", RundownNames.NameOf(clip.Rights));
        Line("Notes", clip.Notes);
        return text.ToString().TrimEnd() + Environment.NewLine;
    }
}
